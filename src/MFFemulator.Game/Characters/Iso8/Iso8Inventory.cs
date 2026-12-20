using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public abstract record Iso8InventoryAction;
public sealed record SetIso8Lock(long Serial, bool Locked) : Iso8InventoryAction;
public sealed record SellIso8(IReadOnlyDictionary<long, long> Quantities) : Iso8InventoryAction;
public sealed record ConvertIso8(IReadOnlyList<long> Serials) : Iso8InventoryAction;

public sealed partial class Iso8Service
{
    // The generic game operations are shared by other inventory domains. Resolve
    // their complete selection against this account inside the transaction.
    public Task<JsonObject?> ChangeInventoryAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> receiptParameters, Iso8InventoryAction action,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(session, operation, receiptParameters, account => action switch
        {
            SetIso8Lock change => SetLock(account, change),
            SellIso8 sale => Sell(account, sale),
            ConvertIso8 conversion => ConvertStones(account, conversion),
            _ => null
        }, cancellationToken);

    private JsonObject? SetLock(Account account, SetIso8Lock action)
    {
        if (FindStone(account, action.Serial) is not { } item) return null;
        var details = ItemState(item);
        var flag = action.Locked ? 1 : 0;
        details["lockYN"] = flag;
        item.DetailsJson = details.ToJsonString();
        return new JsonObject { ["isn"] = item.InstanceId, ["lockYN"] = flag };
    }

    private JsonObject? Sell(Account account, SellIso8 action)
    {
        var sold = new List<(AccountItem Item, long Count)>();
        var worn = ReferencedStones(account);
        long reward = 0;
        foreach (var (serial, count) in action.Quantities)
        {
            var item = account.Items.SingleOrDefault(x => x.InstanceId == serial);
            if (item is null || !CanRemove(item, worn) || count <= 0 || count > item.Quantity
                || (IsIso8(item.ItemType) && item.Quantity != 1)
                || (!IsIso8(item.ItemType) && item.ItemType is not (IndividualEnhancementMaterialType or 319))
                || content.Item(item.ItemId) is not { } info || (int)info["item_type"]! != item.ItemType)
                return null;
            reward = checked(reward + count * (long)info["sell_price"]!);
            sold.Add((item, count));
        }
        if (sold.Count == 0) return null;
        var successful = new JsonArray();
        foreach (var (item, count) in sold)
        {
            var change = InventoryChanges.Consume(account, item, count);
            successful.Add(new JsonObject { ["itemISN"] = change.InstanceId, ["itemQty"] = change.Quantity });
        }
        return new JsonObject { ["success"] = successful, ["fail"] = new JsonArray(),
            ["coin"] = CurrencyChanges.Add(account, "gcoin", reward) };
    }

    private JsonObject? ConvertStones(Account account, ConvertIso8 action)
    {
        var sources = new List<AccountItem>();
        var worn = ReferencedStones(account);
        var results = new Dictionary<int, int>();
        long price = 0;
        foreach (var serial in action.Serials)
        {
            if (FindStone(account, serial) is not { } item || !CanRemove(item, worn)
                || content.Conversion(item.ItemType, Grade(item)) is not { } rule) return null;
            var result = (int)rule["result_item_id"]!;
            if (content.Item(result) is null) return null;
            results[result] = checked(results.GetValueOrDefault(result) + (int)rule["result_quantity"]!);
            price = checked(price + (long)rule["price"]!);
            sources.Add(item);
        }
        if (sources.Count == 0 || sources.Distinct().Count() != sources.Count) return null;
        foreach (var item in sources) InventoryChanges.Consume(account, item, 1);
        CurrencyChanges.Spend(account, "gcoin", price);
        var updates = new JsonArray();
        var rewards = new JsonArray();
        foreach (var (id, count) in results)
        {
            var definition = content.Item(id)!;
            foreach (var row in InventoryChanges.Add(account, id, (int)definition["item_type"]!,
                         (int)definition["max_stack"]!, count))
                updates.Add(ProjectItem(row, ItemState(row)));
            rewards.Add(new JsonObject { ["hl"] = 0, ["ahgi"] = 0, ["cx"] = 0, ["jp"] = 0,
                ["qty"] = count, ["type"] = 100, ["value"] = id });
        }
        return new JsonObject { ["updateItemList"] = updates, ["attachedItemList"] = rewards };
    }

    // Lock state is UI metadata, not a new server-side ban on an explicit
    // manual selection. Never consume an instance still referenced by a deck.
    private static bool CanRemove(AccountItem item, HashSet<long> worn) =>
        !worn.Contains(item.InstanceId) && (int?)ItemState(item)["wear"] != 1;

    internal static HashSet<long> ReferencedStones(Account account)
    {
        var references = new HashSet<long>();
        foreach (var hero in account.Characters)
        {
            if (JsonNode.Parse(hero.DetailsJson)?["isoDeckList"] is not JsonArray decks) continue;
            foreach (var deck in decks)
            {
                if ((string?)deck?["slots"] is not { } slots) continue;
                foreach (var serial in slots.Split(','))
                    if (long.TryParse(serial, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
                        references.Add(id);
            }
        }
        return references;
    }
}
