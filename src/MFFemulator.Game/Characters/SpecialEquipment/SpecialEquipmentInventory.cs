using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed partial class SpecialEquipmentService
{
    // 12.4.1 HeroInfo.IsOpenSpecialEquip examines the persisted slot-2
    // row. A mounted type-17 piece also establishes ownership in imports.
    private static bool IsSecondOpen(Hero hero) =>
        hero.Value["specialEquipContentInfo"] is JsonArray contents &&
            contents.OfType<JsonObject>().Any(x => (int?)x["slotNo"] == 2) || hero.Slot(SecondarySlot) is not null;

    private static void PreserveSecondSlot(Hero hero)
    {
        var contents = GetContents(hero);
        if (!contents.OfType<JsonObject>().Any(x => (int?)x["slotNo"] == 2))
            WritePreset(contents, 2, [0, 0]);
    }

    private JsonObject? Equip(Account account, EquipSpecialGear action)
    {
        if (!IsSlot(action.Slot) || FindHero(account, action.Hero) is not { } hero ||
            FindGear(account, action.Serial) is not { } item ||
            action.Slot == SecondarySlot && !IsSecondOpen(hero)) return null;
        var existing = hero.Slot(action.Slot);
        var response = Item(item); // original full inventory row, before removal
        var projected = Fields(item);
        foreach (var f in new[] { "isn", "qty", "wear", "lockYN", "enPt" }) projected.Remove(f);
        projected["id"] = item.ItemId;
        projected["gid"] = hero.Group;
        projected["type"] = action.Slot;
        projected["ep"] = (int?)response["enPt"] ?? 0;
        projected["uru"] = new JsonArray(Enumerable.Range(0, 5).Select(_ =>
            (JsonNode)new JsonObject { ["amp"] = false, ["id"] = 0 }).ToArray());
        InventoryChanges.Consume(account, item, 1);
        if (existing is not null) hero.Equipments[hero.Equipments.IndexOf(existing)] = projected;
        else hero.Equipments.Add(projected);
        if (action.Slot == SecondarySlot) PreserveSecondSlot(hero);
        hero.Save();
        return response;
    }

    private JsonObject? Unequip(Account account, UnequipSpecialGear action)
    {
        if (FindTarget(account, new(0, action.Hero, action.Slot)) is not { Hero: { } hero } target ||
            data.Mix(InventoryType, target.Template.Grade) is not { } rule ||
            !CurrencyChanges.TrySpendCrystals(account, rule.Unequip)) return null;
        if (action.Slot == SecondarySlot) PreserveSecondSlot(hero);
        var copy = target.Value.DeepClone().AsObject();
        foreach (var f in new[] { "gid", "uru", "ep", "id", "type" }) copy.Remove(f);
        copy["enPt"] = (int?)target.Value["ep"] ?? 0;
        copy["wear"] = 0;
        copy["lockYN"] = 0;
        var item = InventoryChanges.Add(account, target.Template.Id, InventoryType, 1, 1).Single();
        item.DetailsJson = copy.ToJsonString();
        hero.Equipments.Remove(target.Value);
        hero.Save();
        return new() { ["heroInfo"] = hero.Project(), ["updateItemList"] = new JsonArray(Item(item)) };
    }

    private JsonObject? Open(Account account, OpenSpecialGearSlot action)
    {
        if (FindHero(account, action.Hero) is not { } hero || IsSecondOpen(hero) ||
            !CurrencyChanges.TrySpendCrystals(account, data.SecondSlotCost)) return null;
        var contents = GetContents(hero);
        WritePreset(contents, 2, [0, 0]);
        hero.Save();
        return new() { ["heroInfo"] = hero.Project() };
    }

    private static JsonObject? SaveContents(Account account, SaveSpecialGearContents action)
    {
        if (FindHero(account, action.Hero) is not { } hero) return null;
        var contents = GetContents(hero);
        foreach (var (slot, values) in action.Contents)
        {
            // Settings are not the purchase path. Existing slots keep their
            // unknown fields; a pre-open request doesn't synthesize slot 2.
            if (slot == 2 && !IsSecondOpen(hero)) continue;
            WritePreset(contents, slot, values);
        }
        hero.Save();
        return new() { ["heroInfo"] = hero.Project() };
    }

    private static JsonArray GetContents(Hero hero)
    {
        if (hero.Value["specialEquipContentInfo"] is JsonArray contents) return contents;
        if (hero.Value["specialEquipContentInfo"] is not null &&
            !JsonNode.DeepEquals(hero.Value["specialEquipContentInfo"], JsonValue.Create("")))
            throw new InvalidDataException("Saved special equipment content presets have an unexpected type.");
        contents = [];
        hero.Value["specialEquipContentInfo"] = contents;
        return contents;
    }

    private static void WritePreset(JsonArray contents, int slot, int[] values)
    {
        var row = contents.OfType<JsonObject>().SingleOrDefault(x => (int?)x["slotNo"] == slot);
        if (row is null)
        {
            row = new JsonObject { ["slotNo"] = slot };
            contents.Add(row);
        }
        row["contentType"] = new JsonArray(values.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
    }

    private JsonObject? Lock(Account account, LockSpecialGear action)
    {
        if (FindGear(account, action.Serial) is not { } item) return null;
        var fields = Fields(item);
        fields["lockYN"] = action.Locked ? 1 : 0;
        item.DetailsJson = fields.ToJsonString();
        return new() { ["isn"] = item.InstanceId, ["lockYN"] = action.Locked ? 1 : 0 };
    }

    private JsonObject? Sell(Account account, SellSpecialGear action)
    {
        if (action.Amounts.Count == 0) return null;
        var selected = new List<(AccountItem Item, long Qty)>();
        long total = 0;
        foreach (var (serial, qty) in action.Amounts)
        {
            var row = account.Items.SingleOrDefault(x => x.InstanceId == serial);
            if (row is null || qty <= 0 || row.Quantity < qty || !NotWorn(row)) return null;
            long price;
            if (row.ItemType == InventoryType && qty == 1 && row.Quantity == 1 &&
                data.Items.TryGetValue(row.ItemId, out var template) && template.Sell > 0) price = template.Sell;
            else if (row.ItemType == 9 && data.Materials.TryGetValue(row.ItemId, out var grade)) price = data.MaterialSell[grade];
            else return null;
            selected.Add((row, qty));
            total = checked(total + price * qty);
        }
        var success = new JsonArray();
        foreach (var (row, qty) in selected)
        {
            InventoryChanges.Consume(account, row, qty);
            success.Add(new JsonObject { ["itemISN"] = row.InstanceId, ["itemQty"] = row.Quantity });
        }
        return new() { ["success"] = success, ["fail"] = new JsonArray(), ["coin"] = CurrencyChanges.Add(account, "gcoin", total) };
    }

    private JsonObject? ConvertItems(Account account, ConvertSpecialGear action)
    {
        if (action.Serials.Count == 0 || action.Serials.Distinct().Count() != action.Serials.Count) return null;
        var selected = new List<AccountItem>();
        var totals = new Dictionary<int, int>();
        long coin = 0;
        foreach (var serial in action.Serials)
        {
            if (FindGear(account, serial) is not { } item ||
                data.Items[item.ItemId] is not { } template || template.Group != data.OrdinaryGroup ||
                !data.Convert.TryGetValue(template.Grade, out var rule)) return null;
            selected.Add(item);
            coin = checked(coin + rule.Cost);
            totals[rule.Id] = checked(totals.GetValueOrDefault(rule.Id) + rule.Qty);
        }
        CurrencyChanges.Spend(account, "gcoin", coin);
        foreach (var item in selected) InventoryChanges.Consume(account, item, 1);
        var updates = new JsonArray();
        var attachments = new JsonArray();
        foreach (var (id, qty) in totals)
        {
            var definition = definitions[id];
            foreach (var row in InventoryChanges.Add(account, id, definition.ItemType, definition.MaxStack, qty))
                updates.Add(Item(row));
            attachments.Add(new JsonObject { ["type"] = 100, ["value"] = id, ["qty"] = qty,
                ["hl"] = 0, ["ahgi"] = 0, ["cx"] = 0, ["jp"] = 0 });
        }
        return new() { ["updateItemList"] = updates, ["attachedItemList"] = attachments };
    }
}
