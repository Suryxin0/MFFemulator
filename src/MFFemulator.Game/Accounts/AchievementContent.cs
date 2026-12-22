using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record AchievementDefinition(int Id, int Category, int Group, int Activity, int Value1, int Value2,
    int Goal, int Prerequisite, int Points, int PassPoints, WarReward[] Rewards);

public sealed record AchievementLevelRule(int Level, int Points, WarReward? Reward);

public sealed class AchievementContent
{
    private sealed record Source(int SchemaVersion, string SourceVersion, string BundleSha256,
        AchievementDefinition[] Definitions, AchievementLevelRule[] Levels);

    private AchievementContent(AchievementDefinition[] definitions, AchievementLevelRule[] levels)
    {
        Definitions = definitions.ToDictionary(row => row.Id);
        Levels = levels;
        Ordinary = definitions.Where(row => row.Category != Achievements.WeeklyCategory).ToArray();
        Weekly = definitions.Where(row => row.Category == Achievements.WeeklyCategory).OrderBy(row => row.Goal).ToArray();
        ByActivity = Ordinary.ToLookup(row => row.Activity);
    }

    public IReadOnlyDictionary<int, AchievementDefinition> Definitions { get; }
    public IReadOnlyList<AchievementLevelRule> Levels { get; }
    internal AchievementDefinition[] Ordinary { get; }
    internal AchievementDefinition[] Weekly { get; }
    internal ILookup<int, AchievementDefinition> ByActivity { get; }

    public static AchievementContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var source = JsonSerializer.Deserialize<Source>(gzip, JsonSerializerOptions.Web);
        if (source is null || source.SchemaVersion != 1 || source.SourceVersion != items.ClientVersion ||
            source.BundleSha256 != items.Source.BundleSha256 ||
            source.Definitions.Length == 0 || source.Levels.Length == 0 ||
            source.Definitions.Select(row => row.Id).Distinct().Count() != source.Definitions.Length ||
            source.Definitions.Any(row => row.Id <= 0 || row.Goal <= 0 || row.Points < 0 || row.PassPoints < 0 ||
                row.Rewards.Any(reward => reward.Quantity <= 0)) ||
            source.Levels.Where((row, index) => row.Level != index + 1 ||
                (index == 0 ? row.Points != 0 : row.Points <= source.Levels[index - 1].Points) ||
                row.Reward is { Quantity: <= 0 }).Any())
            throw new InvalidDataException("Achievement rules do not match the active content.");
        return new(source.Definitions, source.Levels);
    }
}
