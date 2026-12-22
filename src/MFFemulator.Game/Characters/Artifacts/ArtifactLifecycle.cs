using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed partial class ArtifactService
{
    private JsonObject? Equip(Account account, IReadOnlyDictionary<string, string> p)
    {
        if (!L(p, "isn", out var serial) || FindArtifact(account, serial) is not { } source ||
            !N(p, "equipType", out var type) || type != ItemType || ResolveHero(account, p) is not { } hero)
            return null;
        var equipments = hero.Details["equipments"]!.AsArray();
        var previous = Equipped(hero);
        var details = JsonNode.Parse(source.DetailsJson)!.AsObject();
        var level = (int?)details["enLv"] ?? 0;
        var progress = (int?)details["enPt"] ?? 0;
        if (!content.GradeLevels[content.Items[source.ItemId].Grade].ContainsKey(level)) return null;
        var transferred = level;
        if (previous is not null)
        {
            if (!content.Items.TryGetValue((int?)previous["id"] ?? 0, out var old) ||
                (int?)previous["enLv"] is not { } oldLevel ||
                !content.Enchant.ContainsKey(oldLevel)) return null;
            if (oldLevel > level)
                transferred = old.HeroGroup == content.Items[source.ItemId].HeroGroup
                    ? oldLevel : Choose(content.Transfer[oldLevel], x => x.Weight, ArtifactContent.ProbabilityScale).Level;
        }
        // User-approved local rule. Partial progress belongs to the
        // incoming artifact, and survives only when its integer level stays the same.
        if (transferred != level) progress = 0;
        var option = OptionsAtLevel(source.ItemId, details, transferred, preservePrimary: transferred == level);
        var reply = ProjectItem(source);
        var equip = details.DeepClone().AsObject();
        foreach (var field in new[] { "isn", "qty", "wear", "lockYN", "enPt" }) equip.Remove(field);
        equip["id"] = source.ItemId; equip["type"] = ItemType; equip["gid"] = hero.Group;
        equip["enLv"] = transferred; equip["ep"] = progress; equip["opt"] = option;
        equip["uru"] = new JsonArray(Enumerable.Range(0, 5)
            .Select(_ => (JsonNode)new JsonObject { ["amp"] = false, ["id"] = 0 }).ToArray());
        InventoryChanges.Consume(account, source, 1);
        if (previous is not null) equipments.Remove(previous);
        equipments.Add(equip);
        hero.Save();
        reply["heroInfo"] = hero.Project(); reply["equip"] = equip.DeepClone();
        return reply;
    }

    private JsonObject? Unequip(Account account, IReadOnlyDictionary<string, string> p)
    {
        if (!N(p, "equipType", out var type) || type != ItemType || ResolveHero(account, p) is not { } hero ||
            Equipped(hero) is not { } equip || !content.Items.TryGetValue((int?)equip["id"] ?? 0, out var definition))
            return null;
        if (!CurrencyChanges.TrySpendCrystals(account, content.RemovePrices[definition.Grade])) return null;
        var details = equip.DeepClone().AsObject();
        foreach (var field in new[] { "gid", "uru", "ep" }) details.Remove(field);
        details["enPt"] = (int?)equip["ep"] ?? 0; details["lockYN"] = 0; details["wear"] = 0;
        var item = InventoryChanges.Add(account, definition.Id, ItemType, 1, 1).Single();
        item.DetailsJson = details.ToJsonString();
        hero.Details["equipments"]!.AsArray().Remove(equip);
        hero.Save();
        return new JsonObject { ["updateItemList"] = new JsonArray(ProjectItem(item)), ["heroInfo"] = hero.Project() };
    }

    private JsonObject? Lock(Account account, long serial, bool locked)
    {
        if (FindArtifact(account, serial) is not { } item) return null;
        var details = JsonNode.Parse(item.DetailsJson)!.AsObject();
        details["lockYN"] = locked ? 1 : 0;
        item.DetailsJson = details.ToJsonString();
        return new JsonObject { ["isn"] = serial, ["lockYN"] = locked ? 1 : 0 };
    }

    private JsonObject? Sell(Account account, IReadOnlyDictionary<long, long> quantities)
    {
        if (quantities.Count == 0) return null;
        var selected = new List<AccountItem>();
        long proceeds = 0;
        foreach (var (serial, quantity) in quantities)
        {
            if (quantity != 1 || FindArtifact(account, serial) is not { } item) return null;
            selected.Add(item);
            proceeds = checked(proceeds + content.Items[item.ItemId].Sell);
        }
        var sold = new JsonArray();
        foreach (var item in selected)
        {
            InventoryChanges.Consume(account, item, 1);
            sold.Add(new JsonObject { ["itemISN"] = item.InstanceId, ["itemQty"] = 0 });
        }
        return new JsonObject { ["success"] = sold, ["fail"] = new JsonArray(),
            ["coin"] = CurrencyChanges.Add(account, "gcoin", proceeds) };
    }

    private JsonObject? Convert(Account account, IReadOnlyList<long> serials) => Recycle(account, serials, true);

    private JsonObject? Disassemble(Account account, IReadOnlyDictionary<string, string> p)
    {
        if (!p.TryGetValue("isnList", out var encoded)) return null;
        string decoded;
        try { decoded = Encoding.ASCII.GetString(System.Convert.FromBase64String(encoded)); }
        catch (FormatException) { return null; }
        var serials = new List<long>();
        foreach (var entry in decoded.Split(','))
        {
            if (!long.TryParse(entry, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var serial) || serial <= 0) return null;
            serials.Add(serial);
        }
        return Recycle(account, serials, false);
    }

    private JsonObject? Recycle(Account account, IReadOnlyList<long> serials, bool convert)
    {
        if (serials.Count == 0 || serials.Distinct().Count() != serials.Count) return null;
        var selected = new List<AccountItem>();
        var totals = new Dictionary<int, int>();
        long cost = 0;
        foreach (var serial in serials)
        {
            if (FindArtifact(account, serial) is not { } item) return null;
            var grade = content.Items[item.ItemId].Grade;
            int reward, quantity;
            if (convert)
            {
                if (!content.Convert.TryGetValue(grade, out var rule)) return null;
                cost = checked(cost + rule.Coin); reward = rule.ItemId; quantity = rule.Qty;
            }
            else
            {
                var rule = content.Break[grade];
                cost = checked(cost + rule.Coin); reward = rule.ItemId; quantity = rule.Qty;
            }
            totals[reward] = checked(totals.GetValueOrDefault(reward) + quantity);
            selected.Add(item);
        }
        CurrencyChanges.Spend(account, "gcoin", cost);
        var updates = new JsonArray();
        foreach (var item in selected)
        {
            InventoryChanges.Consume(account, item, 1);
            if (!convert) updates.Add(ProjectItem(item));
        }
        var attachments = new JsonArray();
        foreach (var (id, quantity) in totals)
        {
            var definition = index.Items.Single(x => x.ItemId == id);
            foreach (var item in InventoryChanges.Add(account, id, definition.ItemType, definition.MaxStack, quantity))
                updates.Add(ProjectItem(item));
            attachments.Add(new JsonObject { ["hl"] = 0, ["ahgi"] = 0, ["cx"] = 0,
                ["jp"] = 0, ["qty"] = quantity, ["type"] = 100, ["value"] = id });
        }
        var result = new JsonObject { ["updateItemList"] = updates };
        if (convert) result["attachedItemList"] = attachments;
        else AchievementEvent.Record(account, AchievementActivity.DisassembleArtifact, amount: selected.Count);
        return result;
    }

    private static HeroState? ResolveHero(Account account, IReadOnlyDictionary<string, string> p)
    {
        if (!N(p, "heroGroupID", out var group)) return null;
        var heroes = account.Characters.Select(x => new HeroState(x, JsonNode.Parse(x.DetailsJson)!.AsObject(), group))
            .Where(x => (int?)x.Details["gid"] == group).ToArray();
        return heroes.Length == 1 && heroes[0].Details["equipments"] is JsonArray ? heroes[0] : null;
    }

    private static JsonObject? Equipped(HeroState hero)
    {
        var slot = hero.Details["equipments"]!.AsArray()
            .OfType<JsonObject>().SingleOrDefault(x => (int?)x["type"] == ItemType);
        if (slot is not null && (int?)slot["gid"] != hero.Group)
            throw new InvalidDataException("Saved artifact equipment does not belong to its containing hero.");
        return slot;
    }

    private sealed record HeroState(AccountCharacter Row, JsonObject Details, int Group)
    {
        public void Save() => Row.DetailsJson = Details.ToJsonString();
        public JsonObject Project()
        {
            var value = Details.DeepClone().AsObject();
            value["id"] = Row.CharacterId; value["lv"] = Row.Level; value["exp"] = Row.Experience;
            return value;
        }
    }
}
