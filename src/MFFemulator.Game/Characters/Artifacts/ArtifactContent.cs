using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record ArtifactPrimary(int Ability, int PublicGroup, int PrivateGroup);
public sealed record ArtifactItem(int Id, int Grade, int HeroGroup, long Sell,
    IReadOnlyDictionary<int, ArtifactPrimary> Primary);
public sealed record ArtifactOption(int Id, int Type, int SkillId, int Min, int Max, int Weight);
public sealed record ArtifactEnchant(long Coin, int MaterialPoint, int Minimum, int Maximum);
public sealed record ArtifactBreak(long Coin, long ChangeCoin, int ItemId, int Qty);
public sealed record ArtifactConvert(long Coin, int ItemId, int Qty);
public sealed record ArtifactTransfer(int Level, int Weight);

public sealed record ArtifactContent(int SchemaVersion, string SourceVersion, string BundleSha256,
    int UnlockStage, int MaxGrade, int MaxLevel, int DustItemId, int DustPoints, int BreakLimit,
    int ChangeMinGrade, int FailureProgress, IReadOnlyDictionary<int, long> RemovePrices,
    IReadOnlyDictionary<int, ArtifactItem> Items, IReadOnlyDictionary<int, IReadOnlyList<ArtifactOption>> OptionGroups,
    IReadOnlyDictionary<int, IReadOnlyDictionary<int, int>> GradeLevels,
    IReadOnlyDictionary<int, ArtifactEnchant> Enchant, IReadOnlyDictionary<int, ArtifactBreak> Break,
    IReadOnlyDictionary<int, ArtifactConvert> Convert, IReadOnlyDictionary<int, IReadOnlyList<ArtifactTransfer>> Transfer)
{
    public const int ProbabilityScale = 1_000_000;
    public const int OptionScale = 10_000;
    public const int FailureProgressScale = 100_000; // Legacy observed enhancement mechanism, not a probability table.

    public static ArtifactContent Load(string path, ItemIndexContent inventory)
    {
        var result = JsonSerializer.Deserialize<ArtifactContent>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing artifact content.");
        var index = inventory.Items.ToDictionary(x => x.ItemId);
        var grades = Enumerable.Range(1, result.MaxGrade).ToHashSet();
        var levels = Enumerable.Range(0, result.MaxLevel + 1).ToHashSet();
        var groups = result.Items.Values.SelectMany(x => x.Primary.Values)
            .SelectMany(x => new[] { x.PublicGroup, x.PrivateGroup }).Where(x => x != 0).ToHashSet();
        if (result.SchemaVersion != 1 || result.SourceVersion != inventory.ClientVersion ||
            !string.Equals(result.BundleSha256, inventory.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            result.UnlockStage <= 0 || result.MaxGrade <= 0 || result.MaxLevel <= 0 ||
            result.ChangeMinGrade < 1 || result.ChangeMinGrade > result.MaxGrade || result.BreakLimit <= 0 ||
            result.DustPoints <= 0 || index.GetValueOrDefault(result.DustItemId)?.ItemType != 129 ||
            result.FailureProgress is < 0 or > FailureProgressScale ||
            !result.Items.Keys.ToHashSet().SetEquals(index.Values.Where(x => x.ItemType == 8).Select(x => x.ItemId)) ||
            result.Items.Any(x => x.Key != x.Value.Id || x.Value.Grade != index[x.Key].Grade ||
                index[x.Key].MaxStack != 1 || x.Value.Sell < 0 || x.Value.HeroGroup < 0 || x.Value.Primary.Count == 0 ||
                x.Value.Primary.Any(p => p.Key != p.Value.Ability || p.Key <= 0 || p.Value.PublicGroup <= 0 || p.Value.PrivateGroup < 0)) ||
            !result.OptionGroups.Keys.ToHashSet().SetEquals(groups) ||
            result.OptionGroups.Values.Any(rows => rows.Count == 0 || rows.Select(x => x.Id).Distinct().Count() != rows.Count ||
                rows.Sum(x => x.Weight) != OptionScale || rows.Any(x => x.Id <= 0 || x.Type <= 0 ||
                    x.SkillId <= 0 || x.Min > x.Max || x.Weight < 0)) ||
            !result.RemovePrices.Keys.ToHashSet().SetEquals(grades) || result.RemovePrices.Values.Any(x => x < 0) ||
            !result.GradeLevels.Keys.ToHashSet().SetEquals(grades) || result.GradeLevels.Values.Any(x =>
                !x.Keys.ToHashSet().SetEquals(levels) || x.Values.Any(v => v <= 0)) ||
            !result.Enchant.Keys.ToHashSet().SetEquals(levels) || result.Enchant.Any(x => x.Key == result.MaxLevel
                ? x.Value != new ArtifactEnchant(0, 0, 0, 0)
                : x.Value.Coin <= 0 || x.Value.MaterialPoint <= 0 || x.Value.Minimum <= 0 ||
                    x.Value.Maximum < x.Value.Minimum || x.Value.Maximum > ProbabilityScale) ||
            !result.Break.Keys.ToHashSet().SetEquals(grades) || result.Break.Any(x => x.Value.Coin < 0 ||
                x.Value.Qty <= 0 || x.Value.ItemId != result.DustItemId || x.Value.ChangeCoin < 0 ||
                (x.Value.ChangeCoin > 0) != (x.Key >= result.ChangeMinGrade)) ||
            !result.Convert.Keys.ToHashSet().SetEquals(grades.Where(x => x >= result.ChangeMinGrade)) ||
            result.Convert.Any(x => x.Value.Coin < 0 || x.Value.Qty <= 0 ||
                index.GetValueOrDefault(x.Value.ItemId) is not { ItemType: 137 } item || item.Grade != x.Key) ||
            !result.Transfer.Keys.ToHashSet().SetEquals(levels.Where(x => x > 0)) ||
            result.Transfer.Any(x => x.Value.Sum(r => r.Weight) != ProbabilityScale ||
                x.Value.Select(r => r.Level).Distinct().Count() != x.Value.Count ||
                x.Value.Any(r => r.Level < 0 || r.Level > x.Key || r.Weight <= 0)))
            throw new InvalidDataException("Artifact rules do not match current inventory content.");
        return result;
    }
}

public sealed record ArtifactPrimaryWeights(string TargetVersion, string BundleSha256, string Mode,
    string WeightSourceVersion, string WeightSourceSha256, IReadOnlyDictionary<int, int> Primary)
{
    public static ArtifactPrimaryWeights Load(string path, ArtifactContent current)
    {
        var result = JsonSerializer.Deserialize<ArtifactPrimaryWeights>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing artifact primary weights.");
        if (result.TargetVersion != current.SourceVersion || result.BundleSha256 != current.BundleSha256 ||
            (result.Mode == "historical-compatibility" ? result.WeightSourceVersion == result.TargetVersion
                : result.Mode != "current" || result.WeightSourceVersion != result.TargetVersion) ||
            result.WeightSourceSha256.Length != 64 || !result.WeightSourceSha256.All(Uri.IsHexDigit) ||
            result.Primary.Values.Any(x => x <= 0) || result.Primary.Values.Sum() != ArtifactContent.ProbabilityScale ||
            current.Items.Values.Any(x => !x.Primary.Keys.ToHashSet().SetEquals(result.Primary.Keys)))
            throw new InvalidDataException("Artifact primary weights do not match every current candidate set.");
        return result;
    }
}
