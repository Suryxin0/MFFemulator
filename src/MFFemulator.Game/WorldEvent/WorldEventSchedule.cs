using System.Globalization;
using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.WorldEvent;

public sealed record WorldEventWindow(int Id, int StageId, int RewardGroup, long StartsAt, long EndsAt);

public sealed class WorldEventSchedule
{
    private const int DaysPerWeek = 7;
    private const int SecondsPerDay = 86_400;
    private const int SecondsPerWeek = DaysPerWeek * SecondsPerDay;
    private static readonly TimeSpan ServerOffset = TimeSpan.FromHours(9);
    private readonly Window[] windows;

    private sealed record Source(int SchemaVersion, string SourceVersion, string BundleSha256, SourceWindow[] Windows);
    private sealed record SourceWindow(int Id, int Day, string StartHour, string EndHour, int StageId, int RewardGroup);
    private sealed record Window(int Id, int StageId, int RewardGroup, int Start, int End);

    private WorldEventSchedule(Window[] windows) => this.windows = windows;

    public static WorldEventSchedule Load(string path, ItemIndexContent items)
    {
        using var input = File.OpenRead(path);
        var source = JsonSerializer.Deserialize<Source>(input, JsonSerializerOptions.Web);
        if (source is not { SchemaVersion: 1, Windows.Length: > 0 } ||
            source.SourceVersion != items.ClientVersion || source.BundleSha256 != items.Source.BundleSha256)
            throw new InvalidDataException("World Event schedule does not match the active content.");

        var windows = source.Windows.Select(ToWindow).OrderBy(row => row.Start).ToArray();
        if (windows.Select(row => row.Id).Distinct().Count() != windows.Length ||
            windows.Zip(windows.Skip(1)).Any(pair => pair.First.End > pair.Second.Start))
            throw new InvalidDataException("World Event schedule has duplicate or overlapping windows.");
        return new(windows);
    }

    public WorldEventWindow CurrentOrNext(long now)
    {
        var serverTime = DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(ServerOffset);
        var offset = (int)serverTime.DayOfWeek * SecondsPerDay + (int)serverTime.TimeOfDay.TotalSeconds;
        var weekStart = now - offset;
        var window = Array.Find(windows, row => row.End > offset);
        if (window is null)
        {
            weekStart += SecondsPerWeek;
            window = windows[0];
        }
        return new(window.Id, window.StageId, window.RewardGroup, weekStart + window.Start, weekStart + window.End);
    }

    private static Window ToWindow(SourceWindow row)
    {
        if (row.Id <= 0 || row.Day is < 1 or > DaysPerWeek || row.StageId <= 0 || row.RewardGroup <= 0 ||
            !TimeOnly.TryParseExact(row.StartHour, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !TimeOnly.TryParseExact(row.EndHour, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) ||
            start >= end)
            throw new InvalidDataException("World Event schedule has an invalid window.");

        var dayOffset = (row.Day - 1) * SecondsPerDay;
        return new(row.Id, row.StageId, row.RewardGroup,
            dayOffset + (int)start.ToTimeSpan().TotalSeconds, dayOffset + (int)end.ToTimeSpan().TotalSeconds);
    }
}
