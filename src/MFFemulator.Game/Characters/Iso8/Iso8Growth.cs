using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed partial class Iso8Service
{
    public const int IndividualEnhancementMaterialType = 304;

    private JsonObject? Enchant(Account account, IReadOnlyDictionary<string, string> p)
    {
        if (!Number(p, "sourceISN", out var serial) || FindStone(account, serial) is not { } source
            || Materials(account, p, serial, IndividualEnhancementMaterialType, 319) is not { } materials) return null;
        var grade = Grade(source);
        var state = ItemState(source);
        var level = (int?)state["enLv"] ?? 0;
        var maximum = (int)content.Rules["enchant_max_level"]!;
        var points = (long?)state["enPt"] ?? 0;
        if (content.EnchantLevel(grade, level + 1) is not { } next || level >= maximum) return null;

        long gain = 0;
        foreach (var (item, quantity) in materials)
        {
            var experience = content.EnchantExp(grade, Grade(item));
            if (experience is null) return null;
            gain = checked(gain + quantity * (long)experience[IsIso8(item.ItemType) ? "getExp" : "getBoostExp"]!);
        }
        var critical = draw((int)content.Rules["probability_scale"]!) < (int)next["x2Prob"]!;
        if (critical) gain = checked((long)(gain * (decimal)content.Rules["big_success_factor"]!));
        points = checked(points + gain);
        while (level < maximum)
        {
            var threshold = (long)content.EnchantLevel(grade, level + 1)!["exp"]!;
            if (points < threshold) break;
            points -= threshold;
            level++;
        }
        if (level == maximum) points = 0;
        foreach (var (item, quantity) in materials) InventoryChanges.Consume(account, item, quantity);
        var coin = CurrencyChanges.Spend(account, "gcoin", checked((long)next["price"]! * materials.Sum(x => x.Quantity)));
        state["enLv"] = level;
        state["enPt"] = points;
        source.DetailsJson = state.ToJsonString();
        Story.EpicQuestActivities.Record(account, Story.EpicQuestActivity.Iso8Enhanced, 1);
        DailyAchievementEvents.Record(account, DailyAchievementActivity.Iso8Enhanced);
        return new JsonObject { ["isn"] = serial, ["enPt"] = points, ["enLv"] = level,
            ["opt"] = state["opt"]?.DeepClone(), ["mISNq"] = MaterialString(materials),
            ["cri"] = critical, ["stats"] = AddStat(account, 9, 1), ["coin"] = coin };
    }

    private JsonObject? Combine(Account account, string operation, IReadOnlyDictionary<string, string> p)
    {
        var batch = operation != "CombineISO8";
        var combineAll = operation == "AllCombineISO8";
        var serials = combineAll ? CombineAllPairs(p) : (
            Serials(p.GetValueOrDefault(batch ? "targetISNListStr" : "targetISN")),
            Serials(p.GetValueOrDefault(batch ? "consumeISNListStr" : "consumeISN")));
        if (serials is not (long[] targets, long[] consumes) ||
            targets.Length != consumes.Length || (!batch && targets.Length != 1)
            || targets.Concat(consumes).Distinct().Count() != targets.Length * 2) return null;
        var preserve = operation == "CombineISO8Multi" && p.GetValueOrDefault("isSameOption") == "1";
        var choices = new List<(AccountItem Source, AccountItem Material, JsonObject Target, string Opt, DeckSlot? Slot)>();
        long price = 0;
        for (var i = 0; i < targets.Length; i++)
        {
            if (FindStone(account, targets[i]) is not { } source || FindStone(account, consumes[i]) is not { } material
                || source.ItemType != material.ItemType || source.ItemId != material.ItemId) return null;
            var grade = Grade(source);
            var state = ItemState(source);
            var materialState = ItemState(material);
            var maximum = (int)content.Rules["enchant_max_level"]!;
            if (grade >= (int)content.Rules["awaken_start_grade"]! || (int?)state["enLv"] != maximum
                || (int?)materialState["enLv"] != maximum || (int?)materialState["wear"] != 0
                || content.Mix(source.ItemType, grade) is not { } mix || content.Stone(source.ItemType, grade + 1) is not { } target)
                return null;
            DeckSlot? slot = null;
            if ((int?)state["wear"] == 1)
            {
                if (batch || !Number(p, "heroGroupID", out var group) || !Number(p, "isoDeckNo", out var deck)
                    || !Number(p, "targetSlot", out var index) || FindSlot(account, group, deck, index, source.InstanceId) is not { } location)
                    return null;
                slot = location;
            }
            int[]? abilities = null;
            if (preserve)
            {
                abilities = Abilities(state);
                var sent = new[] { p.GetValueOrDefault("optionID1Str"), p.GetValueOrDefault("optionID2Str") }
                    .Where(x => !string.IsNullOrEmpty(x));
                if (abilities is null || !sent.SequenceEqual(abilities.Select(x => x.ToString(CultureInfo.InvariantCulture)))) return null;
            }
            if (GenerateOptions(target, abilities) is not { } options) return null;
            price = checked(price + (long)mix["price"]!);
            choices.Add((source, material, target, options, slot));
        }

        var rows = new JsonArray();
        foreach (var (source, material, target, options, slot) in choices)
        {
            InventoryChanges.Consume(account, source, 1);
            InventoryChanges.Consume(account, material, 1);
            var row = InventoryChanges.Add(account, (int)target["item_id"]!, source.ItemType, 1, 1).Single();
            var state = ItemState(row);
            state["opt"] = options;
            if (slot is not null)
            {
                state["wear"] = 1;
                slot.Slots[slot.Index] = row.InstanceId;
                slot.Deck["slots"] = string.Join(',', slot.Slots);
                slot.Hero.DetailsJson = slot.Details.ToJsonString();
            }
            row.DetailsJson = state.ToJsonString();
            rows.Add(ProjectItem(row, state));
        }
        var coin = CurrencyChanges.Spend(account, "gcoin", price);
        JsonObject desc;
        if (combineAll)
        {
            var updated = new JsonArray(choices.SelectMany(x => new[] { x.Source, x.Material })
                .Select(InventoryChanges.ProjectItem).ToArray());
            foreach (var row in rows) updated.Add(row!.DeepClone());
            desc = new() { ["mix"] = rows, ["updateItemList"] = updated };
        }
        else
        {
            desc = batch ? new JsonObject { ["newISO8ItemList"] = rows } : rows[0]!.DeepClone().AsObject();
            desc[batch ? "materialIsnList" : "mISN"] = new JsonArray(choices
                .SelectMany(x => new[] { x.Source.InstanceId, x.Material.InstanceId })
                .Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        }
        desc["stats"] = AddStat(account, 10, choices.Count);
        desc["coin"] = coin;
        Story.EpicQuestActivities.Record(account, Story.EpicQuestActivity.Iso8Combined, choices.Count);
        DailyAchievementEvents.Record(account, DailyAchievementActivity.Iso8Combined, choices.Count);
        return desc;
    }

    private static (long[]?, long[]?) CombineAllPairs(IReadOnlyDictionary<string, string> p)
    {
        if (p.GetValueOrDefault("data") is not { Length: > 0 } raw || !Number(p, "cnt", out var count))
            return (null, null);
        var fields = raw.Split(',');
        if (count != fields.Length) return (null, null);
        var targets = new long[fields.Length];
        var materials = new long[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            var pair = fields[i].Split('-');
            if (pair.Length != 2 || !Positive(pair[0], out targets[i]) || !Positive(pair[1], out materials[i]))
                return (null, null);
        }
        return (targets, materials);
    }

    private JsonObject? Awaken(Account account, string operation, IReadOnlyDictionary<string, string> p)
    {
        if (!Number(p, "sourceISN", out var serial) || FindStone(account, serial) is not { } source
            || Materials(account, p, serial, 319) is not { } materials) return null;
        var grade = Grade(source);
        var minimum = (int)content.Rules["awaken_start_grade"]!;
        var maximum = (int)content.Rules["maximum_grade"]!;
        var direct = operation == "AwakenDirectISO8";
        long targetGrade = grade + 1;
        if (direct && !Number(p, "grade", out targetGrade)) return null;
        var state = ItemState(source);
        if (grade < minimum || targetGrade <= grade || targetGrade > maximum
            || (int?)state["enLv"] != (grade == minimum ? (int)content.Rules["enchant_max_level"]! : 0)) return null;
        // In-place awakening keeps the serial. The direct variant omits the
        // equipped location; the single-step variant sends it for a worn item.
        if (!direct && (int?)state["wear"] == 1
            && (!Number(p, "heroGroupID", out var group) || !Number(p, "heroID", out var heroId)
                || !Number(p, "isoDeckNo", out var deck) || !Number(p, "materialSlot", out var slot)
                || FindSlot(account, group, deck, slot, serial)?.Hero.CharacterId != heroId)) return null;
        long price = 0, required = 0;
        for (var step = grade; step < targetGrade; step++)
        {
            if (content.Mix(source.ItemType, step) is not { } mix) return null;
            price = checked(price + (long)mix["price"]!);
            required = checked(required + (long)mix["awaken_quantity"]!);
        }
        // The client can select a six-star stone even after ordinary +5
        // enhancement. Its enhancement level neither changes its grade nor
        // gives it extra material units. Keep reroll eligibility separate.
        if (materials.Sum(x => x.Quantity) != required
            || materials.Any(x => !IsAwakenMaterial(x.Item, minimum, allowEnhanced: true))
            || content.Stone(source.ItemType, (int)targetGrade) is not { } target || Abilities(state) is not { } abilities
            || GenerateOptions(target, abilities) is not { } opt) return null;
        foreach (var (item, quantity) in materials) InventoryChanges.Consume(account, item, quantity);
        var coin = CurrencyChanges.Spend(account, "gcoin", price);
        source.ItemId = (int)target["item_id"]!;
        state["opt"] = opt; state["enPt"] = 0; state["enLv"] = 0;
        source.DetailsJson = state.ToJsonString();
        return new JsonObject { ["item"] = ProjectItem(source, state), ["mISNq"] = MaterialString(materials), ["coin"] = coin };
    }

    private JsonObject? ChangeOption(Account account, IReadOnlyDictionary<string, string> p)
    {
        if (!Number(p, "sourceISN", out var serial) || !Number(p, "materialISN", out var materialIsn)
            || serial == materialIsn || FindStone(account, serial) is not { } source
            || account.Items.SingleOrDefault(x => x.InstanceId == materialIsn && x.Quantity > 0) is not { } material) return null;
        var minimum = (int)content.Rules["awaken_start_grade"]!;
        if (Grade(source) != (int)content.Rules["maximum_grade"]!
            || (IsIso8(material.ItemType) && (material.ItemType != source.ItemType || FindStone(account, materialIsn) is null))
            || (int?)ItemState(material)["wear"] != 0 || !IsAwakenMaterial(material, minimum)
            || GenerateOptions(content.Item(source.ItemId)!, null) is not { } opt) return null;
        InventoryChanges.Consume(account, material, 1);
        CurrencyChanges.Spend(account, "gcoin", (long)content.Rules["option_change_price"]!);
        var state = ItemState(source);
        state["opt"] = opt;
        source.DetailsJson = state.ToJsonString();
        return new JsonObject { ["item"] = ProjectItem(source, state), ["mISN"] = materialIsn,
            ["updateItemList"] = ProjectItem(material, ItemState(material)) };
    }

    private List<(AccountItem Item, long Quantity)>? Materials(Account account, IReadOnlyDictionary<string, string> p,
        long source, params int[] supportTypes)
    {
        if (!Number(p, "cnt", out var count) || !Number(p, "tcnt", out var total)
            || p.GetValueOrDefault("materialISN") is not { Length: > 0 } raw) return null;
        var items = new List<(AccountItem, long)>();
        var seen = new HashSet<long> { source };
        foreach (var entry in raw.Split(','))
        {
            var pair = entry.Split('-');
            if (pair.Length != 2 || !Positive(pair[0], out var isn) || !Positive(pair[1], out var quantity) || !seen.Add(isn))
                return null;
            var item = account.Items.SingleOrDefault(x => x.InstanceId == isn);
            if (item is null || item.Quantity < quantity || (int?)ItemState(item)["wear"] != 0
                || (int?)content.Item(item.ItemId)?["item_type"] != item.ItemType
                || (IsIso8(item.ItemType) ? item.Quantity != 1 : !supportTypes.Contains(item.ItemType))) return null;
            items.Add((item, quantity));
        }
        return count == items.Count && total == items.Sum(x => x.Item2) ? items : null;
    }

    private bool IsAwakenMaterial(AccountItem item, int grade, bool allowEnhanced = false) => item.ItemType == 319
        ? item.ItemId == 7106
        : IsIso8(item.ItemType) && Grade(item) == grade && (allowEnhanced || (int?)ItemState(item)["enLv"] == 0);

    private int Grade(AccountItem item) => (int?)content.Item(item.ItemId)?["grade"] ?? 0;
    private static JsonObject ItemState(AccountItem item) => JsonNode.Parse(item.DetailsJson)!.AsObject();
    private static JsonObject ProjectItem(AccountItem item, JsonObject state)
    {
        var row = state.DeepClone().AsObject();
        row["isn"] = item.InstanceId; row["id"] = item.ItemId;
        row["type"] = item.ItemType; row["qty"] = item.Quantity;
        return row;
    }

    internal string GenerateRewardOptions(int itemId) =>
        GenerateOptions(content.Item(itemId) ?? throw new InvalidDataException("Unknown ISO-8 reward."), null)
        ?? throw new InvalidDataException("Missing ISO-8 reward options.");

    private string? GenerateOptions(JsonObject target, int[]? preserved)
    {
        var groups = target["option_groups"]!.AsArray().Select(x => (int)x!).ToArray();
        if (preserved is not null && preserved.Length != groups.Length) return null;
        var values = new List<string>();
        for (var i = 0; i < groups.Length; i++)
        {
            var candidates = content.Options(groups[i]);
            var roll = preserved is null ? draw(candidates.Sum(x => (int)x!["weight"]!)) : 0;
            var row = preserved is null ? candidates.First(x => (roll -= (int)x!["weight"]!) < 0)
                : candidates.SingleOrDefault(x => (int)x!["ability_id"]! == preserved[i]);
            if (row is null) return null;
            var min = (int)row["minimum"]!;
            var value = min + draw((int)row["maximum"]! - min + 1);
            values.Add($"{groups[i]}-{(int)row["ability_id"]!}-{value}");
        }
        return string.Join(',', values);
    }

    private static int[]? Abilities(JsonObject state)
    {
        if ((string?)state["opt"] is not { Length: > 0 } text) return null;
        var values = new List<int>();
        foreach (var entry in text.Split(','))
        {
            var fields = entry.Split('-');
            if (fields.Length != 3 || !int.TryParse(fields[1], out var value)) return null;
            values.Add(value);
        }
        return values.ToArray();
    }

    private sealed record DeckSlot(AccountCharacter Hero, JsonObject Details, JsonObject Deck, long[] Slots, int Index);
    private static DeckSlot? FindSlot(Account account, long group, long number, long index, long serial)
    {
        var hero = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == group);
        if (hero is null || index >= 8) return null;
        var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
        var deck = (details["isoDeckList"] as JsonArray)?.OfType<JsonObject>().SingleOrDefault(x => (int?)x["no"] == number);
        if ((string?)deck?["slots"] is not { } raw || Serials(raw, allowZero: true) is not { Length: 8 } slots
            || slots[index] != serial) return null;
        return new DeckSlot(hero, details, deck!, slots, (int)index);
    }

    private static long[]? Serials(string? raw, bool allowZero = false)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        var fields = raw.Split(',');
        var numbers = new long[fields.Length];
        for (var i = 0; i < fields.Length; i++)
            if (!long.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])
                || (!allowZero && numbers[i] == 0)) return null;
        return numbers;
    }

    private static bool Positive(string text, out long number) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;
    private static string MaterialString(IEnumerable<(AccountItem Item, long Quantity)> items) =>
        string.Join(',', items.Select(x => $"{x.Item.InstanceId}-{x.Quantity}"));

    private static JsonArray AddStat(Account account, int index, int amount)
    {
        var row = account.Progress.SingleOrDefault(x => x.Name == "iso8Stats");
        var stats = row is null ? new JsonArray(new JsonNode?[12]) : JsonNode.Parse(row.ValueJson)!.AsArray();
        for (var i = 0; i < stats.Count; i++) if (stats[i] is null) stats[i] = 0L;
        stats[index] = checked((long)stats[index]! + amount);
        if (row is null) account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "iso8Stats", ValueJson = stats.ToJsonString() });
        else row.ValueJson = stats.ToJsonString();
        return stats;
    }
}
