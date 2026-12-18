using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed partial class EmblemService
{
    private const string PendingSelectionField = "emblemCollectionChoices";

    public static int PendingSelectionCount(Account account) => PendingChoices(account).Count;

    public JsonObject MailList(Account account, long now) => new()
    {
        ["err"] = 0,
        ["now"] = now,
        ["desc"] = new JsonObject { ["mailList"] = PendingChoices(account),
            ["ugi"] = CurrencyChanges.Project(account), ["probVersion"] = data.ProbabilityRevision },
    };

    private void AddRandomReward(Account account, JsonObject reply, EmblemPool pool)
    {
        var roll = RandomNumberGenerator.GetInt32(1_000_000);
        foreach (var reward in pool.Candidates)
        {
            roll -= reward.Weight;
            if (roll >= 0) continue;
            var added = awards.Add(account, reward);
            reply["updateItemList"] = ItemRows(added);
            reply["attachedItemList"] = new JsonArray(RewardRow(reward.ItemId, reward.Qty, reward.Highlight));
            return;
        }
        throw new InvalidDataException("Emblem collection reward has no outcome for the draw.");
    }

    private static void QueueChoice(Account account, JsonObject reply, EmblemReward reward, long now)
    {
        var pending = PendingChoices(account);
        // One entitlement per collection threshold, committed with its claim.
        var number = checked(reward.CollectionId * 1000L + reward.GradeTotal);
        pending.Add(new JsonObject
        {
            ["no"] = number, ["sType"] = 11, ["st"] = now, ["sNo"] = 0,
            ["aType"] = reward.RewardType, ["aQty"] = reward.RewardQty, ["aID"] = reward.RewardValue,
            // The native mailbox requires a future timer. The server keeps
            // the entitlement until chosen, with no server-side expiry.
            ["kt"] = int.MaxValue, ["nm"] = "", ["mNo"] = 0,
        });
        AccountProgressFragments.Save(account, PendingSelectionField, pending);
        reply["isSendMail"] = 1;
        reply["unreadMailCount"] = pending.Count;
        reply["attachedItemList"] = new JsonArray(RewardRow(reward.RewardValue, reward.RewardQty, 0, 307));
    }

    private JsonObject? ChooseReward(Account account, ChooseEmblemReward action)
    {
        var pending = PendingChoices(account);
        if (pending.OfType<JsonObject>().SingleOrDefault(x => (long?)x["no"] == action.MailNo) is not { } mail ||
            (int?)mail["aID"] is not { } poolId || !data.Pools.TryGetValue(poolId, out var pool) || pool.Type != 307 ||
            pool.Candidates.SingleOrDefault(x => x.ItemId == action.ItemId) is not { } reward) return null;
        var added = awards.Add(account, reward);
        pending.Remove(mail);
        AccountProgressFragments.Save(account, PendingSelectionField, pending);
        var row = RewardRow(reward.ItemId, reward.Qty, reward.Highlight);
        row["jp"] = reward.Jackpot;
        row["ahgi"] = 0;
        row["cx"] = 0;
        return new JsonObject
        {
            ["no"] = action.MailNo, ["unreadMailCount"] = pending.Count,
            ["attachList"] = new JsonArray(row), ["updateItemList"] = ItemRows(added),
        };
    }

    private static JsonArray PendingChoices(Account account) =>
        AccountProgressFragments.Read(account, PendingSelectionField)?.AsArray() ?? new JsonArray();

    private static JsonArray ItemRows(IReadOnlyList<AccountItem> rows) =>
        new(rows.Select(x => (JsonNode?)InventoryChanges.ProjectItem(x)).ToArray());

    private static JsonObject RewardRow(int id, int qty, int highlight, int type = 100) =>
        new() { ["hl"] = highlight, ["id"] = 0, ["orderID"] = 0, ["qty"] = qty, ["type"] = type, ["value"] = id };
}
