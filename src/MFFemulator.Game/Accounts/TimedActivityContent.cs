using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record TimedActivityTask(int Id, int Activity, int Value1, int Value2, int Goal,
    int Prerequisite, bool Daily, WarReward[] Rewards);

public sealed record TimedActivityDefinition(int Id, int Kind, long Start, long End, int ClientGroup, int TaskGroup,
    JsonObject Listing, TimedActivityTask[] Tasks)
{
    internal bool IsActive(long now) => now >= Start && now <= End;
}

public sealed class TimedActivityContent
{
    private sealed record Source(int SchemaVersion, string SourceVersion, string BundleSha256,
        TimedActivityDefinition[] Instances);

    private readonly Dictionary<int, TimedActivityDefinition> instances;
    internal IReadOnlySet<int> TaskIds { get; }

    private TimedActivityContent(TimedActivityDefinition[] rows)
    {
        instances = rows.ToDictionary(row => row.Id);
        TaskIds = rows.SelectMany(row => row.Tasks).Select(task => task.Id).ToHashSet();
    }

    public IEnumerable<TimedActivityDefinition> Active(long now) => instances.Values.Where(row => row.IsActive(now));

    public bool HasSingleClaim(int achievementId) =>
        instances.Values.Any(row => row.Kind == 21 && row.Tasks.Any(task => task.Id == achievementId));

    public TimedActivityDefinition? FindSingleClaim(int achievementId, long now) =>
        Active(now).FirstOrDefault(row => row.Kind == 21 && row.Tasks.Any(task => task.Id == achievementId));

    public TimedActivityDefinition? FindActive(int eventId, long now) =>
        instances.GetValueOrDefault(eventId) is { } instance && instance.IsActive(now) ? instance : null;

    public static TimedActivityContent Load(string path, ItemIndexContent itemIndex)
    {
        using var file = File.OpenRead(path);
        var source = JsonSerializer.Deserialize<Source>(file, JsonSerializerOptions.Web);
        if (source is null || source.SchemaVersion != 1 || source.SourceVersion != itemIndex.ClientVersion ||
            source.BundleSha256 != itemIndex.Source.BundleSha256 || source.Instances.Length == 0 ||
            source.Instances.Any(row => row.Id <= 0 || row.Kind is not (21 or 59 or 60) || row.Start <= 0 || row.End < row.Start ||
                row.ClientGroup <= 0 || row.TaskGroup <= 0 || row.Tasks.Length == 0 ||
                row.Tasks.Any(task => task.Id <= 0 || task.Goal <= 0 || task.Rewards.Length == 0 ||
                    task.Rewards.Any(reward => reward.Quantity <= 0)) ||
                row.Tasks.Select(task => task.Id).Distinct().Count() != row.Tasks.Length ||
                row.Tasks.Any(task => task.Prerequisite != 0 && row.Tasks.All(required => required.Id != task.Prerequisite))) ||
            source.Instances.Select(row => row.Id).Distinct().Count() != source.Instances.Length)
            throw new InvalidDataException("Timed activities do not match the active content.");
        return new(source.Instances);
    }
}
