using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Timeline;

public sealed class TimelineOfflineOpponent
{
    private static readonly string[] HeroFields = ["id", "gid", "lv", "grade", "pg", "aLv", "attrLv"];
    private static readonly string[] HeroSlots = ["hero1", "hero2", "hero3"];
    private readonly JsonElement snapshot;

    internal TimelineOfflineOpponent(long id, int leagueId, int arenaPoint, JsonElement snapshot)
    {
        Id = id;
        LeagueId = leagueId;
        ArenaPoint = arenaPoint;
        this.snapshot = snapshot;
    }

    public long Id { get; }
    public int LeagueId { get; }
    public int ArenaPoint { get; }

    public JsonObject Snapshot(bool full = true)
    {
        var result = JsonObject.Create(snapshot)!;
        result["uID"] = Id;
        result["nick"] = PlayerProfile.EncodeNickname(string.Create(CultureInfo.InvariantCulture,
            $"时间线对手 {LeagueId}-{Id % 10_000:000}"));
        result["leagueID"] = LeagueId;
        result["arenaPoint"] = ArenaPoint;
        if (full) return result;

        result.Remove("isoData");
        foreach (var slot in HeroSlots)
        {
            var hero = result[slot]!.AsObject();
            var summary = new JsonObject();
            foreach (var field in HeroFields)
                if (hero[field] is { } value)
                    summary[field] = value.DeepClone();
            result[slot] = summary;
        }
        return result;
    }
}

public sealed class TimelineOpponentCatalog
{
    public const string FileName = "timeline-opponents.json";
    public const int FirstOfflineOpponentId = 2_100_000_000;
    private readonly IReadOnlyDictionary<long, TimelineOfflineOpponent> byId;
    private readonly IReadOnlyDictionary<int, IReadOnlyList<TimelineOfflineOpponent>> leagues;

    private TimelineOpponentCatalog(IEnumerable<TimelineOfflineOpponent> opponents)
    {
        byId = opponents.ToDictionary(opponent => opponent.Id);
        leagues = byId.Values.GroupBy(opponent => opponent.LeagueId).ToDictionary(league => league.Key,
            league => (IReadOnlyList<TimelineOfflineOpponent>)Array.AsReadOnly(league.OrderBy(opponent => opponent.Id).ToArray()));
    }

    public static TimelineOpponentCatalog Empty { get; } = new([]);

    public static TimelineOpponentCatalog Load(string path, TimelineContent content)
    {
        if (!File.Exists(path)) return Empty;
        using var stream = File.OpenRead(path);
        try
        {
            var catalog = JsonSerializer.Deserialize<CatalogFile>(stream, JsonSerializerOptions.Web);
            var knownLeagues = content.Leagues.Select(league => league.Id).ToHashSet();
            if (catalog is null || catalog.SchemaVersion != 1 || string.IsNullOrWhiteSpace(catalog.SourceClientVersion) ||
                catalog.TargetClientVersion != content.SourceVersion || catalog.Opponents is null ||
                !string.Equals(catalog.TargetBundleSha256, content.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
                catalog.Opponents.Any(row => !IsValid(row, knownLeagues)) ||
                catalog.Opponents.Select(row => row.Id).Distinct().Count() != catalog.Opponents.Length)
                throw new InvalidDataException("Timeline opponent catalog has invalid data or targets different content.");

            return new(catalog.Opponents.Select(row => new TimelineOfflineOpponent(row.Id, row.LeagueId, row.ArenaPoint, row.Snapshot)));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Timeline opponent catalog could not be loaded.", ex);
        }
    }

    public TimelineOfflineOpponent? Find(long opponentId) => byId.GetValueOrDefault(opponentId);

    public IReadOnlyList<TimelineOfflineOpponent> Candidates(int leagueId, long? previousOpponentId = null)
    {
        if (!leagues.TryGetValue(leagueId, out var pool))
        {
            var fallback = leagues.Keys.Where(league => league < leagueId).DefaultIfEmpty().Max();
            if (!leagues.TryGetValue(fallback, out pool)) return [];
        }
        if (pool.Count < 2 || previousOpponentId is null) return pool;
        return pool.Where(opponent => opponent.Id != previousOpponentId).ToArray();
    }

    private static bool IsValid(OpponentRow? row, HashSet<int> leagues)
    {
        if (row is null || row.Id is < FirstOfflineOpponentId or > int.MaxValue || row.ArenaPoint < 0 ||
            !leagues.Contains(row.LeagueId) || row.Snapshot.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var slot in new[] { "hero1", "hero2", "hero3" })
            if (!row.Snapshot.TryGetProperty(slot, out var hero) || hero.ValueKind != JsonValueKind.Object ||
                !hero.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number ||
                !id.TryGetInt32(out var idValue) || idValue <= 0)
                return false;
        return true;
    }

    private sealed record CatalogFile(int SchemaVersion, string SourceClientVersion, string TargetClientVersion,
        string TargetBundleSha256, OpponentRow[] Opponents);

    private sealed record OpponentRow(long Id, int LeagueId, int ArenaPoint, JsonElement Snapshot);
}
