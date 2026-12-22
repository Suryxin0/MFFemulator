using System.Globalization;
using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record SwordEnchant(int Level, int EnchantProb, int MaterialQty, int EnchantCost, int RemovePrice);
public sealed record SwordOption(int Id, int Type, int Min, int Max, int SkillId, int Prob);
public sealed record SwordBreak(int Level, int RewardId, int RewardQty, int BreakCost);
public sealed record SwordConversion(int ConvertItemGrade, int ConvertCost, int ResultItemId, int ResultItemQty);
public sealed record SwordUsage(int StageType, int StageGroupId, int Sort);
public sealed record SwordPick(int Level, int Element);

public sealed record SwordContent(int SchemaVersion, string SourceVersion, string BundleSha256, string ProbabilityRevision,
    int BlankId, int SwordId, int MaxLevel, Dictionary<int, int> SellPrices, Dictionary<int, int> Forms,
    Dictionary<int, SwordEnchant> Enchant, Dictionary<int, Dictionary<int, int[]>> RuneWeights,
    Dictionary<int, SwordBreak> Breaks, SwordConversion Conversion,
    Dictionary<int, Dictionary<int, int>> OptionGroups, Dictionary<int, SwordOption[]> Options,
    int UndoItemId, int UndoLimit, Dictionary<int, int> UndoCosts, int BatchLimit, int BreakLimit, int RerollGold,
    Dictionary<int, int> FixPrices, Dictionary<int, SwordUsage[]> Contents)
{
    public IReadOnlyDictionary<int, SwordPick> Picks { get; init; } = new Dictionary<int, SwordPick>();

    public static SwordContent Load(string path, ItemIndexContent inventory)
    {
        var rules = JsonSerializer.Deserialize<SwordContent>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Sword data is empty.");
        var items = inventory.Items.ToDictionary(x => x.ItemId);
        var levels = Enumerable.Range(1, rules.MaxLevel).ToHashSet();
        var elements = rules.OptionGroups.Keys.ToHashSet();
        if (rules.SchemaVersion is not (2 or 3) || rules.SourceVersion != inventory.ClientVersion ||
            !string.Equals(rules.BundleSha256, inventory.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            rules.MaxLevel < 1 || items.GetValueOrDefault(rules.BlankId)?.ItemType != SwordService.BlankType ||
            rules.Forms.GetValueOrDefault(0) != rules.SwordId ||
            !rules.Forms.Where(x => x.Key > 0).Select(x => x.Key).ToHashSet().SetEquals(elements) ||
            !rules.Forms.Values.ToHashSet().SetEquals(items.Values.Where(x => x.ItemType == SwordService.ItemType).Select(x => x.ItemId)) ||
            items.GetValueOrDefault(rules.Conversion.ResultItemId)?.ItemType != SwordService.GrowthType ||
            !rules.SellPrices.Keys.ToHashSet().SetEquals(rules.Forms.Values.Append(rules.BlankId).Append(rules.Conversion.ResultItemId)) ||
            !rules.Enchant.Keys.ToHashSet().SetEquals(levels) || rules.Enchant.Any(x =>
                x.Value.Level != x.Key || x.Value.EnchantProb != 1_000_000 || x.Value.MaterialQty < 1 ||
                x.Value.EnchantCost < 0 || x.Value.RemovePrice < 0) ||
            !rules.Breaks.Keys.ToHashSet().SetEquals(levels) || rules.Breaks.Any(x =>
                x.Key != x.Value.Level || x.Value.BreakCost < 0 || x.Value.RewardQty < 1 || !rules.RuneWeights.ContainsKey(x.Value.RewardId)) ||
            !rules.RuneWeights.Keys.ToHashSet().SetEquals(items.Values.Where(x => x.ItemType == SwordService.RuneType).Select(x => x.ItemId)) ||
            rules.SchemaVersion == 3 && (rules.Picks.Count != elements.Count * levels.Count ||
                !rules.Picks.Values.Select(pick => (pick.Element, pick.Level)).ToHashSet()
                    .SetEquals(elements.SelectMany(element => levels.Select(level => (element, level))))) ||
            rules.RuneWeights.Values.Any(x => !x.Keys.ToHashSet().SetEquals(levels) ||
                x.Values.Any(w => w.Length != elements.Count || w.Any(n => n < 0) || w.Sum() != 1_000_000)) ||
            rules.OptionGroups.Values.Any(x => !x.Keys.ToHashSet().SetEquals(levels)) ||
            !rules.Options.Keys.ToHashSet().SetEquals(rules.OptionGroups.Values.SelectMany(x => x.Values)) ||
            rules.Options.Values.Any(x => x.Any(o => o.Prob < 0 || o.Min > o.Max) || x.Sum(o => o.Prob) != 10_000) ||
            rules.Conversion.ConvertItemGrade != rules.MaxLevel ||
            rules.Conversion.ConvertCost < 0 || rules.Conversion.ResultItemQty < 1 || !items.ContainsKey(rules.UndoItemId) ||
            rules.UndoCosts.Count == 0 || rules.UndoCosts.Values.Any(n => n < 1) ||
            rules.FixPrices.Values.Any(n => n < 0) || rules.BatchLimit < 1 || rules.BreakLimit < 1 || rules.RerollGold < 0)
            throw new InvalidDataException("Sword rules do not match the target inventory catalog.");
        return rules;
    }

    public string RollOption(int element, int slot, Func<int, int> draw)
    {
        var group = OptionGroups[element][slot];
        var roll = draw(10_000);
        foreach (var row in Options[group])
        {
            roll -= row.Prob;
            if (roll >= 0) continue;
            var value = row.Type == 99999 ? row.SkillId :
                row.Min == row.Max ? row.Min : row.Min + draw(row.Max - row.Min + 1);
            return FormattableString.Invariant($"{group}-{row.Type}-{value}-{element}");
        }
        throw new InvalidDataException("Sword option draw is outside its verified group.");
    }

    internal int RollElement(int rune, int level, Func<int, int> draw)
    {
        var weights = RuneWeights[rune][level];
        var roll = draw(1_000_000);
        for (var i = 0; i < weights.Length; i++)
        {
            roll -= weights[i];
            if (roll < 0) return i + 1;
        }
        throw new InvalidDataException("Sword element draw is outside its verified group.");
    }

    internal int OptionElement(string option) =>
        int.TryParse(option.AsSpan(option.LastIndexOf('-') + 1), NumberStyles.None,
            CultureInfo.InvariantCulture, out var element) && OptionGroups.ContainsKey(element)
            ? element : throw new InvalidDataException("Stored sword option does not have a known element.");
}
