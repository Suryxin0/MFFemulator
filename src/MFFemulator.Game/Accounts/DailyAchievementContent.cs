using System.Text.Json;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record DailyAchievementDefinition(int Id, int Group, DailyAchievementActivity Activity, int Goal,
    int Value1, int Value2, WarReward[] Rewards, int PassPoints = 0);

public sealed record DailyAchievementContent(int SchemaVersion, string SourceVersion, string BundleSha256,
    int[] StarterTasks, DailyAchievementDefinition[] Definitions)
{
    public static DailyAchievementContent Load(string path, ItemIndexContent items)
    {
        var result = JsonSerializer.Deserialize<DailyAchievementContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (result is null || result.SchemaVersion != 1 || result.SourceVersion != items.ClientVersion ||
            !string.Equals(result.BundleSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            result.StarterTasks is not { Length: > 0 } || result.Definitions is not { Length: > 0 } ||
            result.Definitions.Select(row => row.Id).Distinct().Count() != result.Definitions.Length ||
            result.Definitions.Any(row => row.Id <= 0 || row.Goal <= 0 || row.Rewards is not { Length: > 0 } ||
                row.Rewards.Any(reward => reward.Quantity <= 0)) ||
            result.StarterTasks.Except(result.Definitions.Select(row => row.Id)).Any())
            throw new InvalidDataException("Daily achievement definitions do not match the active content.");
        return result;
    }
}
