using System.Globalization;
using System.Text.Json;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Content;

namespace MFFemulator.Server.Catalog;

public sealed record EquipmentAbilityLabel(string Name, bool Percent);

public sealed record EquipmentLabels(string TextSha256, string LocalizationSha256,
    Dictionary<int, EquipmentAbilityLabel> Abilities, Dictionary<int, string> Skills,
    Dictionary<int, string> IsoSets, Dictionary<int, string> SwordElements, Dictionary<int, string> CardColors,
    Dictionary<int, string> FixedStats)
{
    internal static EquipmentLabels Load(string path, ItemIndexContent items)
    {
        var labels = JsonSerializer.Deserialize<EquipmentLabels>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing localized equipment names.");
        if (!string.Equals(labels.TextSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(labels.LocalizationSha256, items.Source.LocalizationBundleSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Localized equipment names do not match the active content.");
        return labels;
    }

    public string AbilityName(int id) => Abilities.GetValueOrDefault(id)?.Name ?? "未收录的属性名称";
    public string SkillName(int id) => Skills.GetValueOrDefault(id) ?? "未收录的技能说明";
    public int Scale(int ability) => Abilities.GetValueOrDefault(ability)?.Percent == true ? 100 : 1;
    public string Unit(int ability) => Scale(ability) == 100 ? "%" : "点";

    public string Number(int value, int ability) =>
        (value / (decimal)Scale(ability)).ToString("0.##", CultureInfo.InvariantCulture);

    public string Amount(int value, int ability) => Number(value, ability) + Unit(ability);

    public string ChoiceName(EquipmentChoice choice)
    {
        var label = choice.Skill == 0 ? AbilityName(choice.Ability) : SkillName(choice.Skill);
        return choice.Element == 0 ? label : $"{SwordElements[choice.Element]} · {label}";
    }

    public string? ProbabilityLabel(RewardProbabilityPool pool, RewardProbabilityRow row)
    {
        if (pool.Key.StartsWith("iso8.set:", StringComparison.Ordinal)) return IsoSets.GetValueOrDefault(row.Value);
        if (pool.Key.StartsWith("sword.rune.", StringComparison.Ordinal)) return SwordElements.GetValueOrDefault(row.Value);
        if (pool.Key.StartsWith("comic-card.color:", StringComparison.Ordinal)) return CardColors.GetValueOrDefault(row.Value);
        if (row.Label?.StartsWith("技能 ", StringComparison.Ordinal) == true) return Skills.GetValueOrDefault(row.Value);
        if (HasAbilityNumber(row)) return Abilities.GetValueOrDefault(row.Value)?.Name;
        return null;
    }

    public string ProbabilityAmount(RewardProbabilityRow row)
    {
        if (row.Maximum == 0) return "—";
        if (HasAbilityNumber(row) && Abilities.ContainsKey(row.Value))
            return row.Minimum == row.Maximum ? Amount(row.Minimum, row.Value) :
                $"{Number(row.Minimum, row.Value)}–{Amount(row.Maximum, row.Value)}";
        return row.Minimum == row.Maximum ? row.Minimum.ToString(CultureInfo.InvariantCulture) : $"{row.Minimum}–{row.Maximum}";
    }

    private static bool HasAbilityNumber(RewardProbabilityRow row) =>
        row.Type == 0 && (row.Label?.StartsWith("属性 ", StringComparison.Ordinal) == true ||
                          row.Label?.StartsWith("首条属性 ", StringComparison.Ordinal) == true);
}
