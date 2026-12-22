using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Server.Protocol;

internal sealed class MailboxResponses(EmblemContent content)
{
    public JsonObject List(Account account, long now) => Envelope(now, new()
    {
        ["mailList"] = MailboxService.List(account, now), ["ugi"] = CurrencyChanges.Project(account),
        ["probVersion"] = content.ProbabilityRevision,
    });

    public JsonObject Single(Account account, MailClaim claim, long now) => Claim(account, claim, now, batch: false);
    public JsonObject Batch(Account account, MailClaim claim, long now) => Claim(account, claim, now, batch: true);

    private JsonObject Claim(Account account, MailClaim claim, long now, bool batch)
    {
        var ugi = CurrencyChanges.Project(account);
        var profile = JsonNode.Parse(account.Progress.Single(x => x.Name == "accountInfo").ValueJson)!;
        var desc = new JsonObject
        {
            ["ugi"] = ugi, ["probVersion"] = content.ProbabilityRevision, ["unreadMailCount"] = claim.PendingCount,
            ["coin"] = ugi["gcoin"]?.DeepClone(), ["energy"] = ugi["ge"]?.DeepClone(),
            ["maxEnergy"] = ugi["gmaxE"]?.DeepClone(), ["energyChargeTime"] = ugi["geCTime"]?.DeepClone(),
            ["chaoticStone"] = profile["chaoticStone"]?.DeepClone(),
            ["itemInPost"] = new JsonArray(), ["goodsInPost"] = new JsonArray(),
            ["attachList"] = new JsonArray(claim.Rewards.Select(x => (JsonNode?)new JsonObject
            {
                ["type"] = x.Type, ["value"] = x.Value, ["qty"] = x.Quantity, ["hl"] = x.Highlight,
                ["jp"] = x.Jackpot, ["ahgi"] = 0, ["cx"] = 0, ["id"] = 0, ["orderID"] = 0,
            }).ToArray()),
        };
        if (batch) desc["mailNoList"] = new JsonArray(claim.Numbers.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        else desc["no"] = claim.Numbers.Single();
        if (claim.SentReward is { } sent)
            desc["sendMailItem"] = new JsonObject { ["type"] = sent.Type, ["value"] = sent.Value, ["qty"] = sent.Quantity };
        if (claim.PackageId is { } package) desc["packageID"] = package;
        if (claim.PostedRewards is { } posted)
            desc["newMailList"] = new JsonArray(posted.Select(x => (JsonNode)new JsonObject
                { ["type"] = x.Type, ["id"] = x.Value, ["qty"] = x.Quantity }).ToArray());
        var updatedItems = claim.UpdatedItems.Concat(claim.LegendExtras?.Granted.Items ?? []).DistinctBy(row => row.InstanceId).ToArray();
        if (updatedItems.Length != 0)
            desc["updateItemList"] = new JsonArray(updatedItems.Select(x => (JsonNode?)InventoryChanges.ProjectItem(x)).ToArray());
        if ((claim.Emblems ?? claim.LegendExtras?.Emblems) is { } emblems)
            desc["attachEmblemList"] = WarResponses.EmblemAttachments(emblems);
        if (claim.Jarvis is { } jarvis) AddJarvis(desc, jarvis);
        if (claim.LegendExtras is { Granted.Rewards.Count: > 0 } legend)
            desc["dynamicPlusRewardList"] = WarFields.RewardRows(legend.Granted.Rewards);
        if (claim.Hero is { } hero) desc["newHeroList"] = new JsonArray(hero.DeepClone());
        if (claim.Costumes is { Count: > 0 } costumes) desc["newCostume"] = costumes.DeepClone();
        if (claim.Agent is { } agent) desc["aro"] = agent.DeepClone();
        if (claim.SquadProgress is { } squads) desc["updateSquadList"] = squads.DeepClone();
        if (claim.Representative is { } representative) desc["repHeroId"] = representative;
        if (claim.Subscription is { } subscription)
        {
            desc["termServiceList"] = WarPaidEntitlement.TermServices(account);
            desc["newTermService"] = new JsonArray(ShopResponses.TermNotification(subscription));
        }
        if (claim.Activated is WarPaidKind.EpicDeluxe or WarPaidKind.LegendExtra)
            desc["termServiceList"] = WarPaidEntitlement.TermServices(account);
        if (claim.Activated == WarPaidKind.LegendExtra)
            desc["newTermService"] = new JsonArray(WarPaidEntitlement.TermServices(account).OfType<JsonObject>()
                .Where(row => (int?)row["abilityID"] == claim.ActivatedAbility && (long?)row["expireTime"] > now)
                .Select(row => (JsonNode)new JsonObject
                {
                    ["newAbilityID"] = row["abilityID"]?.DeepClone(), ["newAbilityValue"] = row["value"]?.DeepClone(),
                    ["newAbilityExpireTime"] = row["expireTime"]?.DeepClone(), ["newAbilityRewardTime"] = row["rt"]?.DeepClone(),
                }).ToArray());
        if (claim.Activated is WarPaidKind.LegendChest or WarPaidKind.LegendExtra)
            desc["dynamicStoryInfo"] = WarPaidEntitlement.CashBox(account);
        return Envelope(now, desc);
    }

    private static JsonObject Envelope(long now, JsonObject desc) => new() { ["err"] = 0, ["now"] = now, ["desc"] = desc };

    internal static void AddJarvis(JsonObject desc, JarvisGrants jarvis)
    {
        desc["attachTeamBuffList"] = new JsonArray(jarvis.Chips.Select(chip => chip.DeepClone()).ToArray());
        desc["updateTeamBuffDataList"] = new JsonArray();
        if (jarvis.Converted.Count > 0)
            desc["convertTeamBuffList"] = new JsonArray(jarvis.Converted.Select(row => (JsonNode)new JsonObject
            {
                ["originTeamBuffID"] = row.Original, ["replacedItemID"] = row.Item, ["replaceQty"] = row.Quantity,
            }).ToArray());
    }

    public static ReceiveMail? ReadSingle(IReadOnlyDictionary<string, string> fields)
    {
        if (!long.TryParse(fields.GetValueOrDefault("mailNo"), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number <= 0 || !int.TryParse(fields.GetValueOrDefault("chosenType"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var kind)) return null;
        var choice = fields.GetValueOrDefault("pickItemID");
        if (choice is null or "-1") return new(number, null, kind);
        return int.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out var item) && item > 0
            ? new(number, item, kind) : null;
    }

    public static ReceiveNormalMail? ReadBatch(IReadOnlyDictionary<string, string> fields) =>
        fields.GetValueOrDefault("category") == "2" && fields.GetValueOrDefault("includeEnergy") is "0" or "1"
            ? new(fields["includeEnergy"] == "1") : null;
}
