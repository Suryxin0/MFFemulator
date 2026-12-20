using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class StageCollectionRequests(StageCollectionService collection, EventTokenArchiveService eventTokens)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        if (operation == "GetCollectionInfo")
            return collection.InfoAsync(session, (_, view, now) => Reply(now, new() { ["collectionInfo"] = Info(view) }), token);
        if (operation == "GetCollectionTokenInfo")
            return eventTokens.InfoAsync(session, (groups, now) => Reply(now, new() { ["ctInfo"] = TokenRows(groups) }), token);
        if (operation == "GetCollectionTokenReward" && Number(fields, "groupID", out var group))
            return eventTokens.ClaimAsync(session, group, fingerprint, ClaimedTokens, token);
        if (operation == "GetCollectionReward" && Number(fields, "rewardID", out var reward))
            return collection.ClaimAsync(session, reward, fingerprint, Claimed, token);
        if (operation == "ConvertCollection" && Number(fields, "collectionID", out var id) &&
            Number(fields, "convertQty", out var quantity) && Materials(fields.GetValueOrDefault("material")) is { } materials)
            return collection.ConvertAsync(session, id, quantity, materials, fingerprint, Converted, token);
        return Task.FromResult<JsonObject?>(null);
    }

    public void WriteInfo(JsonObject desc, Account account)
    {
        foreach (var (key, value) in Info(collection.Project(account))) desc[key] = value?.DeepClone();
    }

    public void WriteTokens(JsonObject desc, Account account) => desc["ctInfo"] = TokenRows(eventTokens.Project(account));

    internal static void WriteDrop(JsonObject desc, StageCollectionDrop? drop)
    {
        if (drop is null) return;
        WriteDrops(desc, [drop]);
    }

    internal static void WriteDrops(JsonObject desc, IReadOnlyList<StageCollectionDrop> drops)
    {
        if (drops.Count == 0) return;
        var items = drops.GroupBy(row => row.ItemId).ToArray();
        desc["collectionReward"] = new JsonArray(items.Select(group => (JsonNode)new JsonObject
            { ["cGID"] = group.First().GroupId, ["cID"] = group.Key, ["qty"] = group.Sum(row => row.Delta) }).ToArray());
        desc["rCList"] = Quantities(items.Select(group => KeyValuePair.Create(group.Key, group.Last().Quantity)));
        desc["rCPList"] = Points(drops.GroupBy(row => row.GroupId).Select(group => KeyValuePair.Create(group.Key, group.Last().Points)));
    }

    internal static JsonObject Info(StageCollectionView view) => new()
    {
        ["cList"] = Quantities(view.Quantities), ["cPList"] = Points(view.Points),
        ["cRList"] = new JsonArray(view.Claimed.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
    };

    private static JsonObject Claimed(Account account, StageCollectionClaim result, long now) => Reply(now, new()
    {
        ["collectionInfo"] = Info(result.View), ["isSendMail"] = 0,
        ["attachedItemList"] = result.Reward is { } reward ? RewardRows([new(reward.Type, reward.Value, reward.Quantity)]) : new JsonArray(),
        ["updateItemList"] = new JsonArray(result.Items.Select(InventoryChanges.ProjectItem).ToArray()),
        ["ugi"] = CurrencyChanges.Project(account),
    });

    private static JsonObject Converted(Account account, StageCollectionConversion result, long now) => Reply(now, new()
    {
        ["convertResult"] = new JsonObject { ["cGID"] = result.Change.GroupId,
            ["cID"] = result.Change.ItemId, ["qty"] = result.Change.Delta },
        ["updateItemList"] = new JsonArray(result.Items.Select(InventoryChanges.ProjectItem).ToArray()),
        ["ugi"] = CurrencyChanges.Project(account),
    });

    private static JsonObject ClaimedTokens(EventTokenClaim claim, long now) => Reply(now, new()
    {
        ["ctrID"] = claim.Reward.GroupId, ["ctrType"] = claim.Reward.RewardType, ["ctrValue"] = claim.Reward.RewardValue,
        ["ctrQty"] = claim.Reward.RewardQty, ["isSendMail"] = 0, ["ctInfo"] = TokenRows(claim.Groups),
        ["updateItemList"] = new JsonArray(claim.Items.Select(InventoryChanges.ProjectItem).ToArray()),
    });

    private static JsonArray TokenRows(IEnumerable<EventTokenGroupState> groups) => new(groups
        .Select(group => (JsonNode)new JsonObject
        {
            ["ctGId"] = group.GroupId, ["ctRwd"] = group.Claimed ? 1 : 0,
            ["ctIds"] = new JsonArray(group.CollectedIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
        }).ToArray());

    private static JsonArray Quantities(IEnumerable<KeyValuePair<int, int>> rows) => new(rows
        .Select(row => (JsonNode)new JsonObject { ["cID"] = row.Key, ["qty"] = row.Value }).ToArray());

    private static JsonArray Points(IEnumerable<KeyValuePair<int, int>> rows) => new(rows
        .Select(row => (JsonNode)new JsonObject { ["cGID"] = row.Key, ["point"] = row.Value }).ToArray());

    private static Dictionary<long, long>? Materials(string? encoded)
    {
        if (encoded is null) return null;
        string text;
        try { text = Encoding.ASCII.GetString(Convert.FromBase64String(encoded.Replace(' ', '+'))); }
        catch (FormatException) { return null; }
        var values = new Dictionary<long, long>();
        foreach (var entry in text.Split(','))
        {
            var pair = entry.Split('-');
            if (pair.Length != 2 || !long.TryParse(pair[0], NumberStyles.None, CultureInfo.InvariantCulture, out var serial) ||
                !long.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || serial <= 0 || amount <= 0)
                return null;
            var previous = values.GetValueOrDefault(serial);
            if (amount > long.MaxValue - previous) return null;
            values[serial] = previous + amount;
        }
        return values;
    }
}
