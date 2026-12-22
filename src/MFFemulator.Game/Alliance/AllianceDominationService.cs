using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Alliance;

public sealed record DominationTimer(int Id, int Group, TimeOnly Start, TimeOnly End);
public sealed record DominationPhase(int Number, long StartsAt, long EndsAt);
public sealed record DominationSeason(int Id, long OpensAt, IReadOnlyDictionary<int, DominationPhase[]> Schedule)
{
    private static readonly TimeSpan GameOffset = TimeSpan.FromHours(9);
    public const int RegistrationWindow = 85_800;
    public const int MatchingWait = 600;

    public static DominationSeason At(long now, IReadOnlyList<DominationTimer> timers)
    {
        var usingGameDay = DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(GameOffset);
        var elapsedDays = ((int)usingGameDay.DayOfWeek - (int)DayOfWeek.Friday + 7) % 7;
        var openingDay = usingGameDay.Date.AddDays(-elapsedDays);
        var opensAt = new DateTimeOffset(openingDay, GameOffset);
        var schedule = timers.GroupBy(row => row.Group).ToDictionary(group => group.Key, group =>
        {
            var date = openingDay.AddDays(1);
            var phases = new List<DominationPhase>();
            TimeOnly? previous = null;
            for (var repeat = 0; repeat < 3; repeat++)
            {
                foreach (var row in group.OrderBy(row => row.Id))
                {
                    if (previous is { } clock && row.Start <= clock) date = date.AddDays(1);
                    var start = new DateTimeOffset(date.Add(row.Start.ToTimeSpan()), GameOffset);
                    var end = new DateTimeOffset(date.Add(row.End.ToTimeSpan()), GameOffset);
                    if (end <= start) end = end.AddDays(1);
                    phases.Add(new(phases.Count + 1, start.ToUnixTimeSeconds(), end.ToUnixTimeSeconds()));
                    previous = row.Start;
                }
            }
            return phases.ToArray();
        });
        var seasonId = ISOWeek.GetYear(openingDay) * 100 + ISOWeek.GetWeekOfYear(openingDay);
        return new(seasonId, opensAt.ToUnixTimeSeconds(), schedule);
    }
}

public enum DominationRegistrationAction { Register, ChangeTime, Cancel }
public sealed record AllianceDominationLobby(AllianceView Alliance, DominationSeason Season,
    AllianceDominationRegistration? Registration, DominationGameView? Game = null,
    int LastPhaseReward = 0, bool FinalRewardClaimed = false, JsonArray? Decks = null, bool ContributionRewardClaimed = false);

public sealed partial class AllianceDominationService(IAllianceAccountStore accounts, AllianceService alliances, AllianceContent content,
    MailboxService mailbox)
{
    public Task<JsonObject?> ReadAsync(AccountSession session, Func<AllianceDominationLobby, long, JsonObject> respond,
        CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, directory, receipts, _, now, cancel) =>
        {
            var lobby = await LobbyAsync(account, directory, receipts, now, cancel);
            return respond(lobby, now);
        }, token);

    public Task<JsonObject?> UpdateAsync(AccountSession session, long allianceId, DominationRegistrationAction action,
        int? timeGroup, string? fingerprint, Func<AllianceDominationLobby, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, directory, receipts, _, now, cancel) =>
        {
            var key = fingerprint is null ? null : $"alliance-domination:{action}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancel) is { } receipt)
                return JsonNode.Parse(receipt.ValueJson)!.AsObject();
            var lobby = await LobbyAsync(account, directory, receipts, now, cancel);
            if (lobby.Alliance.Alliance is not { } clan || clan.Id != allianceId ||
                !AllianceService.IsMember(lobby.Alliance.Membership, clan))
                return null;
            if (action != DominationRegistrationAction.Cancel &&
                (timeGroup is not int group || !lobby.Season.Schedule.ContainsKey(group))) return null;

            var current = lobby.Registration;
            if (action == DominationRegistrationAction.Cancel)
            {
                if (current is not null && current.WithdrawnAt is null)
                {
                    current.WithdrawnAt = now;
                    current.UpdatedAt = now;
                }
            }
            else if (current is null)
            {
                if (action != DominationRegistrationAction.Register) return null;
                current = new AllianceDominationRegistration
                {
                    AllianceId = allianceId, Season = lobby.Season.Id, TimeGroup = timeGroup!.Value,
                    RegisteredAt = now, UpdatedAt = now,
                };
                directory.Add(current);
            }
            else
            {
                if (current.WithdrawnAt is not null && action != DominationRegistrationAction.Register) return null;
                current.TimeGroup = timeGroup!.Value;
                current.UpdatedAt = now;
                current.WithdrawnAt = null;
            }

            var response = respond(lobby with { Registration = current }, now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    private async Task<AllianceDominationLobby> LobbyAsync(Account account, IAllianceDirectory directory,
        IHeroGrowthReceiptStore receipts, long now,
        CancellationToken token)
    {
        var view = await alliances.ViewAsync(directory, account.Id, null, token);
        var season = DominationSeason.At(now, content.DominationTimers);
        var registered = view is { Membership: { Role: not AllianceRole.Applicant }, Alliance: { } guild } ?
            await directory.DominationRegistrationAsync(guild.Id, season.Id, token) : null;
        DominationGameView? game = null;
        if (view is { Membership: { Role: not AllianceRole.Applicant }, Alliance: { } own })
        {
            var matches = await LoadMatchesAsync(directory, season, now, token);
            if (matches.FirstOrDefault(match => match.FirstAllianceId == own.Id || match.SecondAllianceId == own.Id) is { } pair)
                game = await ReadGameAsync(directory, season, pair, now, token);
        }
        var decks = ReadDecks(account);
        if (game is null) return new(view, season, registered, Decks: decks);
        var last = 0;
        foreach (var phase in game.State.ClosedPhases.AsEnumerable().Reverse())
        {
            if (await receipts.FindAsync(RewardKey(game.Match, phase.Number), token) is null) continue;
            last = phase.Number;
            break;
        }
        var final = await receipts.FindAsync(RewardKey(game.Match, null), token) is not null;
        var contribution = await receipts.FindAsync(ContributionKey(game.Match), token) is not null;
        return new(view, season, registered, game, last, final, decks, contribution);
    }
}
