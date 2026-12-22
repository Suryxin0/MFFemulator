using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Server.Protocol;

public sealed record ItemUseDispatchResult(bool Handled, JsonObject? Response);

// One wire entry point; each owning domain still validates the selected
// instance and commits consumption, the effect and replay receipt together.
public sealed class ItemUseDispatcher(Iso8Service iso8, HeroTypeService heroTypes,
    HeroTypeResponses typeResponses, HeroGrowthService growth, HeroGrowthResponses growthResponses,
    PotentialTicketService potential, HeroPromotionTicketService promotion, UniformService uniforms, UruService uru,
    ArtifactService artifacts, SpecialEquipmentService specialEquipment, ComicCardService cards, ItemPackageService packages,
    PowerSavingThemeService themes, PlayerProfileRequests playerProfile, LobbyThemeService lobbyThemes)
{
    private const string Operation = "UseItem";

    public async Task<ItemUseDispatchResult> DispatchAsync(AccountSession session, IReadOnlyDictionary<string, string> p,
        CancellationToken cancellationToken)
    {
        var itemType = p.GetValueOrDefault("itemType");
        if (int.TryParse(itemType, out var cardType) && cardType == ComicCardService.ReawakenTicketType)
        {
            var action = ComicCardRequests.Parse(Operation, p);
            return new(true, action is null ? null : await cards.ExecuteAsync(session, Operation,
                MutationFingerprint.For(p), action, cancellationToken));
        }
        if (int.TryParse(itemType, out var specialType) &&
            (specialType == SpecialEquipmentService.InventoryType || SpecialEquipmentService.IsTicket(specialType)))
        {
            var action = SpecialEquipmentRequests.Parse(Operation, p);
            return new(true, action is null ? null : await specialEquipment.ExecuteAsync(session, Operation,
                MutationFingerprint.For(p), action, cancellationToken));
        }
        if (itemType == "8")
            return new(true, await artifacts.HandleAsync(session, Operation, p, cancellationToken));
        if (int.TryParse(itemType, out var itemKind) && itemKind == UruContent.TicketType)
            return new(true, await uru.HandleAsync(session, Operation, p, cancellationToken));
        if (int.TryParse(itemType, out var uniformType) && UniformService.HandlesItem(uniformType))
            return new(true, await uniforms.HandleAsync(session, Operation, p, cancellationToken));
        if (int.TryParse(itemType, out var type) && (Iso8Service.IsIso8(type) || type == 340))
            return new(true, await iso8.HandleAsync(session, Operation, p, cancellationToken));
        if (type == PlayerProfileService.NicknameTicketType)
            return new(true, await playerProfile.RenameAsync(session, p, cancellationToken));
        if (type == PowerSavingThemeService.ItemType)
            return new(true, long.TryParse(p.GetValueOrDefault("isn"), out var themeSerial)
                ? await themes.ActivateAsync(session, themeSerial, MutationFingerprint.For(p),
                    PowerSavingThemeResponses.Change, cancellationToken) : null);
        if (type == LobbyThemeService.ItemType)
            return new(true, long.TryParse(p.GetValueOrDefault("isn"), out var lobbyThemeSerial)
                ? await lobbyThemes.ActivateAsync(session, lobbyThemeSerial,
                    p.ContainsKey("cKey") ? MutationFingerprint.For(p) : null,
                    LobbyThemeResponses.Change, cancellationToken) : null);
        if (type is 307 or 350 or 351 || ItemPackageContent.IsContainer(type))
        {
            if (!long.TryParse(p.GetValueOrDefault("isn"), out var packageSerial) ||
                !int.TryParse(p.GetValueOrDefault("cnt"), out var packageCount) ||
                string.IsNullOrEmpty(p.GetValueOrDefault("cKey"))) return new(true, null);
            int? choice = null;
            if (type == 307)
            {
                var selected = p.GetValueOrDefault("pickItemID") ?? p.GetValueOrDefault("pickItemId") ??
                    p.GetValueOrDefault("append")?.Split(',', 2)[0];
                if (!int.TryParse(selected, out var selectedId)) return new(true, null);
                choice = selectedId;
            }
            return new(true, await packages.OpenAsync(session, MutationFingerprint.For(p), new(packageSerial, type, packageCount, choice),
                ItemPackageResponses.Open, cancellationToken));
        }

        if (HeroTypeService.HandlesTicket(itemType))
        {
            var result = await heroTypes.HandleAsync(session, Operation, p, cancellationToken);
            return new(true, result is null ? null : typeResponses.Project(result));
        }

        if (itemType == "100" || (itemType == "302" && p.GetValueOrDefault("type") == "1"))
        {
            var result = await growth.HandleAsync(session, Operation, p, cancellationToken);
            return new(true, result is null ? null : growthResponses.Project(result));
        }

        if (HeroGrowthService.IsGrowthTicket(type))
        {
            if (!int.TryParse(p.GetValueOrDefault("heroGroupID"), out var ticketGroup) ||
                !long.TryParse(p.GetValueOrDefault("isn"), out var ticketSerial)) return new(true, null);
            var result = await growth.UseTicketAsync(session, type, ticketSerial, ticketGroup,
                MutationFingerprint.For(p), cancellationToken);
            return new(true, result is null ? null : HeroGrowthResponses.Ticket(result));
        }

        if (HeroPromotionTicketService.Handles(type))
        {
            var isTranscendence = type == 330;
            if (!int.TryParse(p.GetValueOrDefault(isTranscendence ? "heroGroupID" : "hgi"), out var promoGroup)
                || !long.TryParse(p.GetValueOrDefault("isn"), out var promoIsn))
                return new(true, null);
            long? hero = null;
            if (!isTranscendence)
            {
                if (!long.TryParse(p.GetValueOrDefault("hi"), out var exactHero)) return new(true, null);
                hero = exactHero;
            }
            var result = await promotion.UseAsync(session, type, promoIsn, promoGroup, hero, p.GetValueOrDefault("cKey"), cancellationToken);
            if (result is null) return new(true, null);
            var desc = result.IsTranscendence ? new JsonObject { ["hero"] = result.Hero.DeepClone() }
                : result.Hero.DeepClone().AsObject();
            desc["isn"] = result.Ticket.InstanceId;
            desc[result.IsTranscendence ? "qty" : "itemQty"] = result.Ticket.Quantity;
            desc["aro"] = result.Agent.DeepClone();
            if (result.Representative is { } representative) desc["repHeroId"] = representative;
            if (result.SquadProgress is { } squads) desc["updateSquadList"] = squads.DeepClone();
            return new(true, new JsonObject { ["err"] = 0, ["now"] = result.Now, ["desc"] = desc });
        }

        if (PotentialTicketAction.ForItemType(type) is null) return new(false, null);
        if (!int.TryParse(p.GetValueOrDefault("heroGroupID"), out var group)
            || !long.TryParse(p.GetValueOrDefault("isn"), out var serial))
            return new(true, null);
        var used = await potential.UseAsync(session, type, serial, group, p.GetValueOrDefault("cKey"), cancellationToken);
        return new(true, used is null ? null : new JsonObject
        {
            ["err"] = 0, ["now"] = used.Now, ["desc"] = new JsonObject
            {
                ["isn"] = used.Ticket.InstanceId, ["qty"] = used.Ticket.Quantity,
                ["hero"] = used.Hero.DeepClone(),
            },
        });
    }
}
