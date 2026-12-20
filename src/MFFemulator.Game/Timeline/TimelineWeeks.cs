using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Timeline;

public sealed class TimelineWeeks(ITimelineAccountStore store, TimelineState state, TimelineContent content, MailboxService mailbox)
{
    private const int TimelineRewardMail = 12;

    public Task<object?> CloseAsync(AccountSession session, CancellationToken token) =>
        store.ExecuteTimelineAsync<object>(session, async (_, directory, _, now, ct) =>
        {
            var candidates = (await directory.WeeklyEntrantsAsync(ct))
                .Select(account => (Account: account, Data: TimelineState.Saved(account)))
                .Where(row => (long?)row.Data?["weeklyResetsAt"] is long end && end <= now)
                .ToArray();
            foreach (var period in candidates.GroupBy(row => (long)row.Data!["weeklyResetsAt"]!))
            {
                var players = period.Select(row => new TimelinePlayer(row.Account, null, null)).ToArray();
                var known = period.ToDictionary(row => row.Account.Id, row => row.Data!);
                foreach (var league in content.Leagues)
                foreach (var entry in state.Rankings(players, league.Id, previousWeek: false))
                    Settle(entry, league, known[entry.Player.Account.Id], period.Key, now);
            }
            return Marker;
        }, token);

    private static readonly object Marker = new();

    private void Settle(TimelineRank entry, TimelineLeague league, JsonObject data, long weekEnd, long now)
    {
        var arena = data["arenaInfo"]!.AsObject();
        var rank = data["arenaRank"] as JsonObject ?? new JsonObject();
        rank["prevLeagueID"] = entry.League;
        rank["prevArenaPoint"] = entry.Points;
        rank["prevRank"] = entry.Place;
        rank["prevUserCnt"] = entry.Count;
        rank["isArenaReset"] = true;
        data["arenaRank"] = rank.Parent is null ? rank : rank.DeepClone();
        data["lastSealedWeek"] = weekEnd;
        data.Remove("weeklyResetsAt");

        var division = Division(entry, league);
        arena["arenaPoint"] = TimelineState.InitialScore;
        arena["leagueID"] = division;
        arena["maxLeagueID"] = Math.Max((int?)arena["maxLeagueID"] ?? entry.League, division);
        arena["weeklyWinCount"] = 0;
        arena["weeklyLoseCount"] = 0;
        arena["weeklyPlayCount"] = 0;
        arena["winStreak"] = 0;
        arena["nextWeeklyResetTime"] = TimelineState.NextObservedWeeklyReset(now);
        var account = entry.Player.Account;
        AccountProgressFragments.Save(account, TimelineState.ProgressField, data);

        var rate = (int)(((long)entry.Place - 1) * 10_000 / entry.Count);
        var ranks = content.RankRewards!;
        var reward = ranks.FirstOrDefault(row => Eligible(row, league.Id, 1, entry.Place)) ??
            ranks.FirstOrDefault(row => Eligible(row, league.Id, 2, rate));
        if (reward is null) return;
        foreach (var item in reward.Rewards)
            mailbox.QueueNormal(account, TimelineRewardMail, now, int.MaxValue, new(item.Type, item.Value, item.Quantity));
    }

    private static bool Eligible(TimelineRankReward row, int league, int type, int value) =>
        row.League == league && row.RankType == type && value >= row.Minimum && value <= row.Maximum;

    private static int Division(TimelineRank entry, TimelineLeague league)
    {
        if (league.PromotionType == 1 && entry.Place <= league.Promotion ||
            league.PromotionType == 2 && entry.Points > league.Promotion) return league.PromotionLeague;
        if (league.DemotionType == 1 && entry.Place > league.Demotion ||
            league.DemotionType == 2 && entry.Points < league.Demotion) return league.DemotionLeague;
        return league.Id;
    }
}
