using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record ShopEmblemConversion(int Id, int Material, int Quantity);
public sealed record ShopEmblemGrants(IReadOnlyList<int> Added, IReadOnlyList<ShopEmblemConversion> Converted,
    IReadOnlyList<AccountItem> Items, JsonObject State);

public sealed partial class EmblemService
{
    internal bool IsEmblem(int id) => data.Emblems.ContainsKey(id);

    internal ShopEmblemGrants GrantShopRewards(Account account, IReadOnlyList<ShopReward> rewards, long now)
    {
        var state = Read(account);
        var owned = state[Emblems]!.AsArray();
        var ids = owned.OfType<JsonObject>().Select(x => (int)x["emblemID"]!).ToHashSet();
        var added = new List<int>();
        var converted = new List<ShopEmblemConversion>();
        var items = new Dictionary<long, AccountItem>();
        foreach (var reward in rewards)
        {
            var rule = data.Emblems[reward.Value];
            if (ids.Add(rule.EmblemId))
            {
                owned.Add(new JsonObject { ["emblemID"] = rule.EmblemId, ["level"] = 1 });
                added.Add(rule.EmblemId);
                continue;
            }
            var material = definitions[rule.MapId];
            foreach (var item in InventoryChanges.Add(account, rule.MapId, material.ItemType, material.MaxStack, rule.EmblemToMapQty))
                items[item.InstanceId] = item;
            converted.Add(new(rule.EmblemId, rule.MapId, rule.EmblemToMapQty));
        }
        if (added.Count > 0) AccountProgressFragments.Save(account, StateField, state);
        return new(added, converted, items.Values.ToArray(), Project(account, now));
    }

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
