using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed partial class SwordService
{
    private JsonObject? Disassemble(Account account, DisassembleSwords action)
    {
        if (action.Serials.Count == 0 || action.Serials.Count > data.BreakLimit ||
            action.Serials.Distinct().Count() != action.Serials.Count) return null;
        var selected = new List<AccountItem>();
        foreach (var serial in action.Serials)
        {
            if (Find(account, serial) is not { ItemType: ItemType } sword || Worn(sword) ||
                !data.Breaks.ContainsKey(Level(sword))) return null;
            selected.Add(sword);
        }
        ReadDeck(account);
        return ApplyDisassembly(account, selected);
    }

    private JsonObject ApplyDisassembly(Account account, IReadOnlyList<AccountItem> swords)
    {
        long cost = 0;
        var rewards = new Dictionary<int, int>();
        foreach (var sword in swords)
        {
            var rule = data.Breaks[Level(sword)];
            cost += rule.BreakCost;
            rewards[rule.RewardId] = checked(rewards.GetValueOrDefault(rule.RewardId) + rule.RewardQty);
            InventoryChanges.Consume(account, sword, 1);
        }
        if (cost > 0) CurrencyChanges.Spend(account, "gcoin", cost);
        var updated = swords.Concat(rewards.SelectMany(x => Add(account, x.Key, x.Value)));
        return new() { ["updateItemList"] = Rows(updated), ["disassembleCount"] = swords.Count, ["disassembleCost"] = cost };
    }

    private JsonObject? Lock(Account account, LockSword action)
    {
        if (Find(account, action.Serial) is not { } sword) return null;
        var fields = Fields(sword);
        fields["lockYN"] = action.Locked ? 1 : 0;
        sword.DetailsJson = fields.ToJsonString();
        return new() { ["isn"] = action.Serial, ["lockYN"] = action.Locked ? 1 : 0 };
    }

    private JsonObject? Sell(Account account, SellSwords action)
    {
        if (action.Quantities.Count == 0) return null;
        var selected = new List<(AccountItem Item, long Quantity)>();
        long proceeds = 0;
        foreach (var (serial, quantity) in action.Quantities)
        {
            if ((Find(account, serial) ?? FindGrowthMaterial(account, serial)) is not { } sword || Worn(sword) ||
                quantity < 1 || quantity > sword.Quantity) return null;
            proceeds = checked(proceeds + (long)data.SellPrices[sword.ItemId] * quantity);
            selected.Add((sword, quantity));
        }
        ReadDeck(account);
        var success = new JsonArray();
        foreach (var (sword, quantity) in selected)
        {
            InventoryChanges.Consume(account, sword, quantity);
            success.Add(new JsonObject { ["itemISN"] = sword.InstanceId, ["itemQty"] = sword.Quantity });
        }
        return new() { ["success"] = success, ["fail"] = new JsonArray(),
            ["coin"] = CurrencyChanges.Add(account, "gcoin", proceeds) };
    }

    private JsonObject? ConvertMaterials(Account account, ConvertSwordMaterials action)
    {
        if (action.Serials.Count == 0 || action.Serials.Distinct().Count() != action.Serials.Count) return null;
        var rule = data.Conversion;
        var selected = new List<AccountItem>();
        foreach (var serial in action.Serials)
        {
            if (Find(account, serial) is not { ItemType: ItemType } sword || Worn(sword) ||
                Level(sword) != rule.ConvertItemGrade) return null;
            selected.Add(sword);
        }
        ReadDeck(account);
        foreach (var sword in selected) InventoryChanges.Consume(account, sword, 1);
        CurrencyChanges.Spend(account, "gcoin", checked((long)rule.ConvertCost * selected.Count));
        var quantity = checked(rule.ResultItemQty * selected.Count);
        return new() { ["updateItemList"] = Rows(Add(account, rule.ResultItemId, quantity)),
            ["attachedItemList"] = new JsonArray(new JsonObject
                { ["hl"] = 0, ["orderID"] = 0, ["qty"] = quantity, ["id"] = 0, ["type"] = 100, ["value"] = rule.ResultItemId }) };
    }
}
