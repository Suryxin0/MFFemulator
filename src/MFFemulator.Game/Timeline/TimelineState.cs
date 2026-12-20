using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Timeline;

public sealed record TimelineRank(TimelinePlayer Player, int Place, int Count, int League, int Points);

public sealed class TimelineState(TimelineContent content)
{
    public const string ProgressField = "timelineArena";

    // This starting score is evidenced at the native mode's first opening in
    // the retained success set. It is a read default for accounts without play.
    internal const int InitialScore = 1000;

    public static JsonObject? Saved(Account account) => AccountProgressFragments.Read(account, ProgressField) as JsonObject;
    public static JsonObject? Arena(Account account) => Saved(account)?["arenaInfo"] as JsonObject;
    public static JsonObject? PersistedRank(Account account) => Saved(account)?["arenaRank"] as JsonObject;

    public int League(Account account) => (int?)Arena(account)?["leagueID"] ?? content.Leagues[0].Id;
    public int Points(Account account) => (int?)Arena(account)?["arenaPoint"] ?? InitialScore;
    public bool HasLeague(int league) => content.Leagues.Any(row => row.Id == league);
    public bool HasChallengerTable(int league) => content.Leagues.Any(row => row.Id == league && row.Size > 0);

    public JsonObject ProjectArena(Account account, long now)
    {
        var arena = Arena(account)?.DeepClone().AsObject() ?? new JsonObject();
        if ((long?)Saved(account)?["dailyResetsAt"] is long reset && reset != ShopService.ResetDay(now))
        {
            arena["arenaLife"] = (int?)arena["arenaMaxLife"] ?? content.StartingKeys;
            arena["dailyRewardCnt"] = 0;
            arena["dailyRechargeCnt"] = 0;
        }
        arena["arenaLife"] ??= content.StartingKeys;
        arena["arenaMaxLife"] ??= content.StartingKeys;
        arena["arenaPoint"] ??= InitialScore;
        arena["leagueID"] ??= content.Leagues[0].Id;
        arena["maxLeagueID"] ??= arena["leagueID"]!.DeepClone();
        arena["maxArenaPoint"] ??= arena["arenaPoint"]!.DeepClone();
        arena["weeklyWinCount"] ??= 0;
        arena["weeklyLoseCount"] ??= 0;
        arena["weeklyPlayCount"] ??= 0;
        arena["winStreak"] ??= 0;
        arena["maxWinStreak"] ??= 0;
        arena["dailyRewardCnt"] ??= 0;
        arena["dailyRechargeCnt"] ??= 0;
        arena["totalWinCount"] ??= 0;
        arena["totalLoseCount"] ??= 0;
        arena["nextWeeklyResetTime"] ??= NextObservedWeeklyReset(now);
        arena["suggest"] ??= new JsonArray();
        arena["ban"] ??= new JsonArray();
        arena["buffHero"] ??= new JsonArray();
        return arena;
    }

    internal JsonObject ForBattle(JsonObject progress, long now)
    {
        var arena = progress["arenaInfo"] as JsonObject;
        if (arena is null)
        {
            arena = new();
            progress["arenaInfo"] = arena;
        }
        arena["arenaMaxLife"] ??= content.StartingKeys;
        var nextDay = ShopService.ResetDay(now);
        if ((long?)progress["dailyResetsAt"] is long reset && reset != nextDay)
        {
            arena["arenaLife"] = arena["arenaMaxLife"]!.DeepClone();
            arena["dailyRewardCnt"] = 0;
            arena["dailyRechargeCnt"] = 0;
        }
        progress["dailyResetsAt"] = nextDay;
        arena["arenaLife"] ??= arena["arenaMaxLife"]!.DeepClone();
        return arena;
    }

    public JsonObject ProjectRank(Account account, TimelineRank[] league, long now)
    {
        var result = PersistedRank(account)?.DeepClone().AsObject() ?? new JsonObject();
        result["leagueID"] = League(account);
        result["arenaPoint"] = Points(account);
        result["rank"] = league.SingleOrDefault(row => row.Player.Account.Id == account.Id)?.Place ?? 0;
        result["userCnt"] = league.Length;
        result["isArenaReset"] ??= false;
        result["wk"] ??= ISOWeek.GetWeekOfYear(DateTimeOffset.FromUnixTimeSeconds(NextObservedWeeklyReset(now)).UtcDateTime);
        return result;
    }

    public TimelineRank[] Rankings(IEnumerable<TimelinePlayer> players, int? league, bool previousWeek)
    {
        if (previousWeek)
            return PreviousRankings(players, league);
        var entrants = new List<(TimelinePlayer Player, int League, int Points)>();
        foreach (var player in players)
        {
            var arena = Arena(player.Account);
            if ((int?)arena?["leagueID"] is not int group || !HasLeague(group) ||
                (int?)arena?["arenaPoint"] is not int points || (int?)arena?["weeklyPlayCount"] is not > 0 ||
                league is not null && group != league) continue;
            entrants.Add((player, group, points));
        }
        return entrants.OrderByDescending(row => row.Points).ThenBy(row => row.Player.Account.Id)
            .Select((row, index) => new TimelineRank(row.Player, index + 1, entrants.Count, row.League, row.Points)).ToArray();
    }

    private TimelineRank[] PreviousRankings(IEnumerable<TimelinePlayer> players, int? league)
    {
        var entries = new List<TimelineRank>();
        foreach (var player in players)
        {
            var previous = PersistedRank(player.Account);
            if ((int?)previous?["prevLeagueID"] is not int group || !HasLeague(group) ||
                (int?)previous?["prevArenaPoint"] is not int points ||
                (int?)previous?["prevRank"] is not (> 0 and var place) ||
                (int?)previous?["prevUserCnt"] is not (> 0 and var count) ||
                league is not null && group != league) continue;
            entries.Add(new(player, place, count, group, points));
        }
        return entries.OrderBy(row => row.Place).ThenBy(row => row.Player.Account.Id).ToArray();
    }

    internal static long NextObservedWeeklyReset(long now)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(now);
        var days = ((int)DayOfWeek.Friday - (int)time.DayOfWeek + 7) % 7;
        var reset = new DateTimeOffset(time.Date.AddDays(days).AddHours(1), TimeSpan.Zero);
        return (reset > time ? reset : reset.AddDays(7)).ToUnixTimeSeconds();
    }
}
