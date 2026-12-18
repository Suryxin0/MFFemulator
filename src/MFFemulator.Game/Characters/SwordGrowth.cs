using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed partial class SwordService
{
    private JsonObject? Enchant(Account account, EnchantSword action)
    {
        if (Find(account, action.Serial) is not { } target || Worn(target) ||
            target.ItemId != data.BlankId && target.ItemId != data.SwordId ||
            !data.Enchant.TryGetValue(Level(target) + 1, out var rule) ||
            FindRune(account, action.Rune, rule.MaterialQty) is not { } rune) return null;
        ReadDeck(account);
        InventoryChanges.Consume(account, rune, rule.MaterialQty);
        var updates = new List<AccountItem>();
        if (target.ItemType == BlankType)
        {
            InventoryChanges.Consume(account, target, 1);
            updates.Add(target);
            target = Add(account, data.SwordId, 1).Single();
        }
        ApplyEnchant(target, rune.ItemId, rule.Level);
        CurrencyChanges.Spend(account, "gcoin", rule.EnchantCost);
        updates.Add(target);
        updates.Add(rune);
        return new() { ["updateItemList"] = Rows(updates), ["enchantItemISN"] = target.InstanceId, ["isSuccess"] = 1 };
    }

    private JsonObject? BatchEnchant(Account account, BatchEnchantSwords action)
    {
        if (action.Count < 1 || action.Count > data.BatchLimit ||
            !data.Enchant.TryGetValue(action.Level + 1, out var rule) ||
            FindRune(account, action.Rune, checked(rule.MaterialQty * action.Count)) is not { } rune ||
            action.Purity.Length != 0 && action.Purity.Length != data.OptionGroups.Count) return null;
        ReadDeck(account);
        var candidates = account.Items.Where(x => x.ItemId == (action.Level == 0 ? data.BlankId : data.SwordId)
            && !Worn(x) && !Locked(x) && Level(x) == action.Level).OrderBy(x => x.InstanceId).ToArray();
        var blankUpdates = new List<AccountItem>();
        AccountItem[] selected;
        if (action.Level == 0)
        {
            if (candidates.Sum(x => x.Quantity) < action.Count) return null;
            var remaining = action.Count;
            foreach (var blank in candidates)
            {
                var consumed = (int)Math.Min(blank.Quantity, remaining);
                InventoryChanges.Consume(account, blank, consumed);
                blankUpdates.Add(blank);
                remaining -= consumed;
                if (remaining == 0) break;
            }
            selected = Add(account, data.SwordId, action.Count).ToArray();
        }
        else
        {
            if (candidates.Length < action.Count) return null;
            selected = candidates.Take(action.Count).ToArray();
        }
        InventoryChanges.Consume(account, rune, checked(rule.MaterialQty * action.Count));
        CurrencyChanges.Spend(account, "gcoin", checked((long)rule.EnchantCost * action.Count));
        foreach (var sword in selected) ApplyEnchant(sword, rune.ItemId, rule.Level);
        var response = new JsonObject
        {
            ["updateItemList"] = Rows(selected.Concat(blankUpdates).Append(rune)),
            ["enchantItemISN"] = new JsonArray(selected.Select(x => (JsonNode?)JsonValue.Create(x.InstanceId)).ToArray()),
        };
        if (action.AutoDisassemble)
        {
            var removed = selected.Where(x => ShouldDisassemble(x, action.Purity)).ToArray();
            var disposal = ApplyDisassembly(account, removed);
            response["updateItemList2"] = disposal["updateItemList"]!.DeepClone();
            response["disassembleCount"] = removed.Length;
            response["disassembleCost"] = disposal["disassembleCost"]!.DeepClone();
        }
        return response;
    }

    private void ApplyEnchant(AccountItem sword, int rune, int level)
    {
        var options = Options(sword);
        if (options.Length != level - 1)
            throw new InvalidDataException("Stored sword options disagree with its level.");
        var element = data.RollElement(rune, level, draw);
        var fields = Fields(sword);
        fields["opt"] = string.Join(',', options.Append(data.RollOption(element, level, draw)));
        fields["enLv"] = level;
        if (!fields.ContainsKey("seuCnt")) fields["seuCnt"] = 0;
        sword.DetailsJson = fields.ToJsonString();
    }

    private bool ShouldDisassemble(AccountItem sword, int[] purity)
    {
        var remaining = data.MaxLevel - Level(sword);
        var options = Options(sword).Select(data.OptionElement).ToLookup(x => x);
        var enabled = purity.Select((target, i) => (Target: target, Element: i + 1))
            .Where(x => x.Target <= data.MaxLevel).ToArray();
        return enabled.Length > 0 && enabled.All(x => options[x.Element].Count() + remaining < x.Target);
    }

    private JsonObject? Undo(Account account, UndoSword action)
    {
        if (Find(account, action.Serial) is not { ItemType: ItemType } sword || sword.ItemId != data.SwordId ||
            Worn(sword) || Level(sword) < 2 || UndoCount(sword) >= data.UndoLimit ||
            !data.UndoCosts.TryGetValue(UndoCount(sword) + 1, out var cost) ||
            account.Items.SingleOrDefault(x => x.InstanceId == action.Ticket &&
                x.ItemId == data.UndoItemId && x.Quantity >= cost) is not { } ticket) return null;
        ReadDeck(account);
        var fields = Fields(sword);
        fields["enLv"] = Level(sword) - 1;
        fields["opt"] = string.Join(',', Options(sword).SkipLast(1));
        fields["seuCnt"] = UndoCount(sword) + 1;
        sword.DetailsJson = fields.ToJsonString();
        InventoryChanges.Consume(account, ticket, cost);
        return new() { ["updateItemList"] = Rows([sword, ticket]) };
    }

    private JsonObject? ConvertForm(Account account, ConvertSword action)
    {
        if (Find(account, action.Serial) is not { } sword || sword.ItemId != data.SwordId ||
            Level(sword) != data.MaxLevel || Worn(sword)) return null;
        ReadDeck(account);
        ApplyForm(sword);
        return new() { ["updateItemList"] = Rows([sword]) };
    }

    private JsonObject? BatchConvert(Account account, BatchConvertSwords action)
    {
        if (action.Count < 1 || action.Count > data.BatchLimit) return null;
        ReadDeck(account);
        var swords = account.Items.Where(x => x.ItemId == data.SwordId && Level(x) == data.MaxLevel
            && !Worn(x) && !Locked(x)).OrderBy(x => x.InstanceId).Take(action.Count).ToArray();
        if (swords.Length != action.Count) return null;
        foreach (var sword in swords) ApplyForm(sword);
        return new() { ["updateItemList"] = Rows(swords) };
    }

    private void ApplyForm(AccountItem sword)
    {
        var options = Options(sword);
        if (options.Length != data.MaxLevel) throw new InvalidDataException("Sword conversion has an incomplete option string.");
        sword.ItemId = data.Forms[data.OptionElement(options[draw(options.Length)])];
    }

    private JsonObject? Reroll(Account account, RerollSword action)
    {
        if (action.Serial == action.Material || Find(account, action.Serial) is not { ItemType: ItemType } target ||
            Level(target) != data.MaxLevel ||
            action.LockedSlots.Any(x => x < 1 || x > data.MaxLevel) ||
            action.LockedSlots.Count != 0 && !data.FixPrices.ContainsKey(action.LockedSlots.Count)) return null;
        // The client's material picker also includes the stackable growth sword regardless of its enchant level.
        var material = FindGrowthMaterial(account, action.Material) ?? Find(account, action.Material);
        if (material is null || Worn(material) ||
            material.ItemType != GrowthType && (material.ItemType != ItemType || Level(material) != data.MaxLevel)) return null;
        ReadDeck(account);
        var options = Options(target);
        if (options.Length != data.MaxLevel) throw new InvalidDataException("Sword reroll has an incomplete option string.");
        if (!CurrencyChanges.TrySpendCrystals(account, data.FixPrices.GetValueOrDefault(action.LockedSlots.Count))) return null;
        var fields = Fields(target);
        fields["opt"] = string.Join(',', options.Select((option, i) => action.LockedSlots.Contains(i + 1)
            ? option : data.RollOption(data.OptionElement(option), i + 1, draw)));
        target.DetailsJson = fields.ToJsonString();
        InventoryChanges.Consume(account, material, 1);
        CurrencyChanges.Spend(account, "gcoin", data.RerollGold);
        return new() { ["updateItemList"] = Rows([target, material]) };
    }

    private AccountItem? FindRune(Account account, long serial, int quantity) =>
        account.Items.SingleOrDefault(x => x.InstanceId == serial && x.ItemType == RuneType &&
            data.RuneWeights.ContainsKey(x.ItemId) && x.Quantity >= quantity);
}
