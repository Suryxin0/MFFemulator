using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Inventory;

public sealed record InventoryAmount(long InstanceId, long Quantity, int LockYN = 0);

// Shared by Story rewards and serial-selected hero growth. Keep instance
// identity and unknown item fields; zero quantities leave only the receipt.
public static class InventoryChanges
{
    public static JsonObject ProjectItem(AccountItem item)
    {
        var row = JsonNode.Parse(item.DetailsJson)!.AsObject();
        row["isn"] = item.InstanceId;
        row["id"] = item.ItemId;
        row["type"] = item.ItemType;
        row["qty"] = item.Quantity;
        return row;
    }

    public static IReadOnlyList<AccountItem> Add(Account account, int itemId, int itemType, int maxStack, int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxStack);
        ArgumentOutOfRangeException.ThrowIfNegative(quantity);
        if (quantity == 0) return [];
        // ITEM stores a raw maximum even for ordinary stackable items. The
        // client only reads non-sentinel maxima for its limited types/IDs.
        var unlimited = IsUnlimitedStack(itemId, itemType, maxStack);
        var changed = new List<AccountItem>();
        foreach (var item in account.Items.Where(x => x.ItemId == itemId && x.ItemType == itemType
                     && (unlimited || x.Quantity < maxStack)).OrderBy(x => x.InstanceId))
        {
            var amount = unlimited ? quantity : Math.Min(quantity, maxStack - item.Quantity);
            item.Quantity = checked(item.Quantity + amount);
            quantity -= (int)amount;
            changed.Add(item);
            if (quantity == 0)
            {
                if (itemType == EventTokenArchiveService.TokenItemType) EventTokenArchiveService.RememberOwnedToken(account, itemId);
                return changed;
            }
        }
        var serial = SerialState(account);
        var last = serial.Last;
        while (quantity > 0)
        {
            var amount = unlimited ? quantity : Math.Min(quantity, maxStack);
            var instance = checked(++last);
            var item = new AccountItem { AccountId = account.Id, InstanceId = instance,
                ItemId = itemId, ItemType = itemType, Quantity = amount,
                DetailsJson = "{\"enPt\":0,\"opt\":\"\",\"lockYN\":0,\"wear\":0,\"enLv\":0}" };
            account.Items.Add(item);
            changed.Add(item);
            quantity -= amount;
        }
        serial.State["last"] = last;
        serial.Fragment.ValueJson = serial.State.ToJsonString();
        if (itemType == EventTokenArchiveService.TokenItemType) EventTokenArchiveService.RememberOwnedToken(account, itemId);
        return changed;
    }

    public static bool IsUnlimitedStack(int itemId, int itemType, int maxStack) =>
        maxStack > 1 && (maxStack == 999 || !HasQuantityLimit(itemId, itemType));

    private static bool HasQuantityLimit(int id, int type) =>
        type is 110 or 111 or 112 or 113 or 121 ||
        id is 115 or 116 or 135 or 234 or 1320001 or 1320002 or 1320003 or 1320004;

    public static InventoryAmount Consume(Account account, AccountItem item, long quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (item.AccountId != account.Id || !account.Items.Contains(item))
            throw new InvalidOperationException("Inventory mutation target is not owned by this account.");
        if (quantity > item.Quantity)
            throw new InvalidOperationException("Inventory mutation exceeds the selected stack.");
        // Validate fields before touching either the serial watermark or item.
        var lockYN = (int?)JsonNode.Parse(item.DetailsJson)!["lockYN"] ?? 0;
        SerialState(account); // Remember removed serials before dropping an exhausted stack.
        item.Quantity -= quantity;
        if (item.Quantity == 0) account.Items.Remove(item);
        if (quantity > 0 && item.ItemType == EventTokenArchiveService.TokenItemType)
            EventTokenArchiveService.RememberOwnedToken(account, item.ItemId);
        return new InventoryAmount(item.InstanceId, item.Quantity, lockYN);
    }

    private static (AccountProgress Fragment, JsonObject State, long Last) SerialState(Account account)
    {
        var fragment = account.Progress.SingleOrDefault(x => x.Name == "inventorySerial");
        var last = account.Items.Count == 0 ? 0 : account.Items.Max(x => x.InstanceId);
        if (fragment is null)
        {
            fragment = new AccountProgress { AccountId = account.Id, Name = "inventorySerial", ValueJson = "{}" };
            account.Progress.Add(fragment);
        }
        var state = JsonNode.Parse(fragment.ValueJson)!.AsObject();
        last = Math.Max(last, (long?)state["last"] ?? 0);
        if ((long?)state["last"] != last)
        {
            state["last"] = last;
            fragment.ValueJson = state.ToJsonString();
        }
        return (fragment, state, last);
    }
}
