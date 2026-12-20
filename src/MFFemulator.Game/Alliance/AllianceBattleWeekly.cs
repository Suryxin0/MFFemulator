using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Alliance;

public sealed record AllianceBattleRound(long AccountId, int Generation, string RunJson, string? Nickname);
public sealed record AllianceWeekMember(long AccountId, int Generation, string Nickname, long Score, long LastRoundAt);
public sealed record AllianceWeekStanding(long AllianceId, string Name, string Country, string Emblem, int Rank, long Score,
    AllianceWeekMember[] Members);
public sealed record AllianceWeeklyRanks(AllianceWeekStanding[] Current, AllianceWeekStanding[] Previous);

public sealed partial class AllianceBattleService
{
    private const int AllianceRankMailSource = 150;

    public Task<T?> WeeklyAsync<T>(AccountSession session, Func<Account, AllianceView, AllianceWeeklyRanks, long, T> respond,
        CancellationToken token) where T : class =>
        accounts.ExecuteAllianceAsync<T>(session, async (account, directory, _, _, now, cancel) =>
        {
            var view = await allianceService.ViewAsync(directory, account.Id, null, cancel);
            return respond(account, view, await ReadWeeklyAsync(directory, now, cancel), now);
        }, token);

    public Task<T?> MailAfterWeeklyResetAsync<T>(AccountSession session, Func<Account, long, T> respond,
        CancellationToken token) where T : class =>
        accounts.ExecuteAllianceAsync<T>(session, async (account, directory, _, _, now, cancel) =>
        {
            await ReadWeeklyAsync(directory, now, cancel);
            await QueueDeferredAllianceRewardsAsync(account, directory, now, cancel);
            return respond(account, now);
        }, token);

    private async Task<AllianceWeeklyRanks> ReadWeeklyAsync(IAllianceDirectory directory, long now, CancellationToken token,
        CompletedBattle? currentFinish = null)
    {
        var activeWeek = AllianceBattleCalendar.WeekStart(now);
        var previousWeek = activeWeek - AllianceBattleCalendar.WeekLength;
        var lastClosed = await directory.LastBattleWeekAsync(activeWeek, token);
        var previous = lastClosed?.StartedAt == previousWeek
            ? JsonSerializer.Deserialize<AllianceWeekStanding[]>(lastClosed.StandingsJson)! : [];
        var pendingFrom = lastClosed is null ? 0 : lastClosed.StartedAt + AllianceBattleCalendar.WeekLength;
        var rounds = (await directory.WeeklyBattleRoundsAsync(pendingFrom, token))
            .Select(ReadRound).OfType<CompletedBattle>().Where(round => round.CompletedAt <= now).ToList();
        if (currentFinish is { Score: > 0 }) rounds.Add(currentFinish);
        if (rounds.Count == 0) return new([], previous);

        var alliances = await directory.BattleAlliancesAsync(rounds.Select(round => round.AllianceId).Distinct().ToArray(), token);
        AllianceWeekStanding[] current = [];
        foreach (var week in rounds.GroupBy(round => AllianceBattleCalendar.WeekStart(round.CompletedAt)).OrderBy(group => group.Key))
        {
            var standings = Standings(week, alliances);
            if (week.Key == activeWeek)
            {
                current = standings;
                continue;
            }

            await QueueWeeklyPrizesAsync(directory, standings, now, token);
            directory.Add(new AllianceBattleWeek { StartedAt = week.Key, StandingsJson = JsonSerializer.Serialize(standings) });
            if (week.Key == previousWeek) previous = standings;
        }
        return new(current, previous);
    }

    private static CompletedBattle? ReadRound(AllianceBattleRound round)
    {
        var saved = JsonNode.Parse(round.RunJson);
        if (saved?[RunField]?.Deserialize<StoredStart>() is not { } started ||
            (long?)saved["finish"]?["now"] is not long completedAt ||
            (long?)saved["finish"]?["desc"]?["calced"] is not > 0)
            return null;

        return new(round.AccountId, round.Generation, started.AllianceId, started.Day, completedAt, BaseMode(started.Mode),
            (long)saved["finish"]!["desc"]!["calced"]!, PlayerProfile.Nickname(round.AccountId, round.Nickname));
    }

    private static AllianceWeekStanding[] Standings(IEnumerable<CompletedBattle> rounds,
        IReadOnlyDictionary<long, AllianceRecord> alliances)
    {
        var totals = rounds.Where(round => alliances.ContainsKey(round.AllianceId)).GroupBy(round => round.AllianceId)
            .Select(group =>
            {
                var alliance = alliances[group.Key];
                var members = group.GroupBy(round => (round.AccountId, round.Generation))
                    .Select(player => new AllianceWeekMember(player.Key.AccountId, player.Key.Generation, player.First().Nickname,
                        player.GroupBy(round => (round.Day, round.Mode)).Sum(day => day.Max(round => round.Score)),
                        player.Max(round => round.CompletedAt)))
                    .OrderByDescending(member => member.Score).ThenBy(member => member.AccountId).ToArray();
                return new AllianceWeekStanding(alliance.Id, alliance.Name, alliance.Country, alliance.Emblem, 0,
                    members.Sum(member => member.Score), members);
            });
        return totals.OrderByDescending(row => row.Score).ThenBy(row => row.AllianceId)
            .Select((row, index) => row with { Rank = index + 1 }).ToArray();
    }

    private async Task QueueWeeklyPrizesAsync(IAllianceDirectory directory, AllianceWeekStanding[] standings, long now,
        CancellationToken token)
    {
        var recipients = standings.SelectMany(row => row.Members.Select(member => (Standing: row, Member: member)))
            .DistinctBy(entry => entry.Member.AccountId).ToArray();
        var accounts = await directory.BattleRewardAccountsAsync(recipients.Select(entry => entry.Member.AccountId).ToArray(), token);
        foreach (var (standing, member) in recipients)
        {
            if (!accounts.TryGetValue(member.AccountId, out var account) || account.Generation != member.Generation)
                continue;
            var rate = (int)(standing.Rank * 10_000L / standings.Length);
            var prize = Prize(AllianceWeekRewardKind.Rank, standing.Rank) ?? Prize(AllianceWeekRewardKind.Rate, rate);
            if (prize is not null) QueuePrize(account, prize.Rewards, now);
            if (standing.Rank == 1 && standing.Members[0] == member &&
                Prize(AllianceWeekRewardKind.Mvp, standing.Rank) is { } mvp)
                QueuePrize(account, mvp.Rewards, now);
        }
    }

    private AllianceWeekReward? Prize(AllianceWeekRewardKind kind, int position) =>
        content.WeeklyRewards.SingleOrDefault(tier => tier.Kind == kind && position >= tier.Minimum && position <= tier.Maximum);

    private void QueuePrize(Account account, IEnumerable<WarReward> rewards, long now)
    {
        foreach (var reward in rewards)
        {
            if (reward.Type == 307)
                mailbox.QueueItemSelector(account, AllianceRankMailSource, now, int.MaxValue, reward.Value);
            else
                mailbox.QueueNormal(account, AllianceRankMailSource, now, int.MaxValue,
                    new(reward.Type, reward.Value, reward.Quantity));
        }
    }

    private sealed record CompletedBattle(long AccountId, int Generation, long AllianceId, long Day, long CompletedAt,
        AllianceBattleMode Mode, long Score, string Nickname);
}
