using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record PotentialTicketAction(int Band, bool Opens, bool Luxury)
{
    // Protocol ITEM_TYPE mapping. Individual item IDs and target levels are
    // read from the current ITEM index, not from a list of historical items.
    public static PotentialTicketAction? ForItemType(int type) => type switch
    {
        325 => new(1, true, false), 326 => new(1, true, true),
        329 => new(2, true, false), 331 => new(2, true, true),
        360 => new(3, true, false), 361 => new(3, true, true),
        322 => new(1, false, false), 323 => new(1, false, true),
        332 => new(2, false, false), 333 => new(2, false, true),
        362 => new(3, false, false), 363 => new(3, false, true),
        _ => null,
    };
}

public sealed record PotentialTicketResult(long Now, InventoryAmount Ticket, JsonObject Hero);

public sealed class PotentialTicketService(IHeroGrowthAccountStore accounts,
    HigherGrowthContent content, ItemIndexContent items)
{
    private readonly IReadOnlyDictionary<int, ItemDefinition> tickets = BuildIndex(content, items);
    private static Dictionary<int, ItemDefinition> BuildIndex(HigherGrowthContent content, ItemIndexContent items)
    {
        if (items.ClientVersion != content.SourceVersion || items.Source.BundleSha256 != content.BundleSha256)
            throw new InvalidDataException("Potential and item data do not come from the same client content.");
        return items.Items.Where(x => PotentialTicketAction.ForItemType(x.ItemType) is not null)
            .ToDictionary(x => x.ItemId);
    }

    public Task<PotentialTicketResult?> UseAsync(AccountSession session, int itemType, long instanceId,
        int group, string? requestId, CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<PotentialTicketResult>(session, async (account, receipts, now, token) =>
        {
            if (PotentialTicketAction.ForItemType(itemType) is not { } action) return null;
            var key = $"potentialTicket:{itemType}:{group}:{instanceId}:" +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(requestId ?? "")));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonSerializer.Deserialize<PotentialTicketResult>(previous.ValueJson, JsonSerializerOptions.Web);

            var item = account.Items.SingleOrDefault(x => x.InstanceId == instanceId);
            if (item is null || item.ItemType != itemType || item.Quantity <= 0 ||
                !tickets.TryGetValue(item.ItemId, out var definition) || definition.ItemType != itemType)
                return null;
            var hero = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == group);
            if (hero is null || !content.Heroes.TryGetValue(hero.CharacterId, out var form) || form.Group != group)
                return null;

            var state = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            if ((int?)state["pg"] is not { } pg) return null;
            var from = action.Band == 1 ? 0 : content.PotentialLimits[action.Band - 2];
            var to = content.PotentialLimits[action.Band - 1];
            var target = action.Opens ? from + 1 : definition.UseValue;
            if (target <= from || target > to ||
                !content.Potentials.TryGetValue($"{group}:{target}", out var targetRule) || targetRule.Band != action.Band)
                return null;

            if (action.Opens)
            {
                var eligibleTier = action.Band switch { 1 => form.Tier > 1, 2 => form.Tier >= 3, _ => form.Tier == 4 };
                var eligibleOrigin = action.Luxury || (action.Band == 1
                    ? HeroGrowTypes.StartTier(form.GrowType) == 1 : form.GrowType is 1 or 4 or 6);
                // Don't use ordinary search completion/gear payment as a ticket requirement.
                if (pg != from || !eligibleTier || !eligibleOrigin ||
                    (action.Band == 1 && (hero.Level != targetRule.RequiredLevel || form.GrowType == 7)) ||
                    (action.Band > 1 && hero.Level < targetRule.RequiredLevel))
                    return null;
                state["psp"] = 0;
            }
            else
            {
                if (pg <= from || pg > target ||
                    !content.Potentials.TryGetValue($"{group}:{pg}", out var sourceRule) || sourceRule.Band != action.Band ||
                    (action.Band < 3 && HeroGrowTypes.StartTier(form.GrowType) != 1) ||
                    (!action.Luxury && (pg + 1 != target || hero.Level < sourceRule.MaximumLevel)) ||
                    hero.Level > targetRule.MaximumLevel || (pg == target && hero.Level == targetRule.MaximumLevel))
                    return null;

                // The target-client item descriptions specify both the new
                // potential grade and the resulting hero level for both ticket modes.
                state["mLv"] = targetRule.MaximumLevel;
                state["rpup"] = 0;
                hero.Level = targetRule.MaximumLevel;
                hero.Experience = 0;
            }

            state["pg"] = target;
            hero.DetailsJson = state.ToJsonString();
            var used = InventoryChanges.Consume(account, item, 1);
            var result = new PotentialTicketResult(now, used, HeroGrowthService.Snapshot(hero));
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
            return result;
        }, cancellationToken);
}
