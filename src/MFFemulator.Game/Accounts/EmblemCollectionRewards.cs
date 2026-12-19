using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed partial class EmblemService
{
    private void AddRandomReward(Account account, JsonObject reply, EmblemPool pool)
    {
        var roll = RandomNumberGenerator.GetInt32(1_000_000);
        foreach (var reward in pool.Candidates)
        {
            roll -= reward.Weight;
            if (roll >= 0) continue;
            var added = awards.Add(account, reward.ItemId, reward.Qty);
            reply["updateItemList"] = ItemRows(added);
            reply["attachedItemList"] = new JsonArray(RewardRow(reward.ItemId, reward.Qty, reward.Highlight));
            return;
        }
        throw new InvalidDataException("Emblem collection reward has no outcome for the draw.");
    }

    private static void QueueChoice(Account account, JsonObject reply, EmblemReward reward, long now)
    {
        // One entitlement per collection threshold, committed with its claim.
        var number = checked(reward.CollectionId * 1000L + reward.GradeTotal);
        MailboxService.QueueEmblemChoice(account, number, reward.RewardValue, reward.RewardQty, now);
        reply["isSendMail"] = 1;
        reply["unreadMailCount"] = MailboxService.Count(account, now);
        reply["attachedItemList"] = new JsonArray(RewardRow(reward.RewardValue, reward.RewardQty, 0, 307));
    }

    private static JsonArray ItemRows(IReadOnlyList<AccountItem> rows) =>
        new(rows.Select(x => (JsonNode?)InventoryChanges.ProjectItem(x)).ToArray());

    private static JsonObject RewardRow(int id, int qty, int highlight, int type = 100) =>
        new() { ["hl"] = highlight, ["id"] = 0, ["orderID"] = 0, ["qty"] = qty, ["type"] = type, ["value"] = id };
}
