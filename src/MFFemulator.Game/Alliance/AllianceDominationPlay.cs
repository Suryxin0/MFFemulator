using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Alliance;

public sealed record DominationSideMember(long AccountId, int Generation, long AllianceId, string Nickname);
public sealed record DominationGuard(int Area, int Order, long AllianceId, long AccountId, int Generation,
    string FirstHeroes, string SecondHeroes);
public sealed record DominationAreaControl(long AllianceId, long Since);
public sealed record DominationSidePhase(long AllianceId, int Areas, int Points);
public sealed record DominationClosedPhase(int Number, DominationSidePhase[] Sides);
public sealed record DominationBattleOutcome(long AllianceId, long AccountId, int Generation, int Area, int Order,
    long TargetAllianceId, long TargetAccountId, int Result, long Time, string? Health);
public sealed record DominationSideRank(long AllianceId, string Name, string Emblem, int Points, int Rank, int Wins);
public sealed record DominationGameView(AllianceDominationMatch Match, AllianceRecord[] Sides, DominationGameState State,
    AllianceDominationContent Map, DominationPhase[] Schedule, DominationSideRank[] Ranks, DominationPhase? LivePhase)
{
    public DominationRewardProgress RewardProgress(AllianceMembership member, long now)
    {
        // MyDominationPacketInfo.GetPlayRewardInitTime uses phases 1, 4 and 7.
        var period = Schedule.LastOrDefault(phase => (phase.Number - 1) % 3 == 0 && phase.StartsAt <= now)?.StartsAt
            ?? Schedule[0].StartsAt;
        var personal = State.Outcomes.Where(row => row.AllianceId == member.AllianceId && row.AccountId == member.AccountId &&
            row.Generation == member.Generation).ToArray();
        return new(State.Areas.Count(row => row.Value.AllianceId == member.AllianceId),
            personal.Count(row => row.Result == 1), personal.Count(row => row.Time >= period));
    }
}

public sealed record DominationRewardProgress(int Areas, int Wins, int Attempts);
public sealed record DominationBattleStart(int Area, int Order, long TargetAlliance, long TargetPlayer, int[] First, int[] Second);
public sealed record DominationStarted(string GameKey, int Stage, DominationBattleStart Request, DominationGuard? Opponent,
    int OpponentLevel);
public sealed record DominationReward(bool Final, bool Granted, WarReward? Reward, AccountItem[] Items,
    WarReward[]? Contribution = null);

public sealed class DominationGameState
{
    public int Group { get; init; }
    public required Dictionary<int, DominationAreaControl> Areas { get; init; }
    public required DominationSideMember[] Members { get; init; }
    public List<DominationGuard> Guards { get; init; } = [];
    public List<DominationClosedPhase> ClosedPhases { get; init; } = [];
    public List<DominationBattleOutcome> Outcomes { get; init; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extensions { get; init; }
}

public sealed partial class AllianceDominationService
{
    private const string DominationRunField = "allianceDominationRun";
    private const int AttemptMailSource = 86;
    private const int ContributionMailSource = 234;

    private sealed record StoredDominationStart(int Season, long PairId, long AllianceId, DominationBattleStart Attack);

    private async Task<AllianceDominationMatch[]> LoadMatchesAsync(IAllianceDirectory directory, DominationSeason season, long now,
        CancellationToken token)
    {
        var cutoff = season.OpensAt + DominationSeason.RegistrationWindow;
        if (now < cutoff + DominationSeason.MatchingWait) return [];

        var existing = await directory.DominationMatchesAsync(season.Id, token);
        var paired = existing.SelectMany(row => new[] { row.FirstAllianceId, row.SecondAllianceId }).ToHashSet();
        var eligible = await directory.DominationRegistrationsAsync(season.Id, cutoff, token);
        var matches = existing.ToList();
        var opening = content.Domination.Areas.Values.Where(row => row.StartingArea).OrderBy(row => row.Id).ToArray();
        foreach (var time in eligible.Where(row => !paired.Contains(row.AllianceId)).GroupBy(row => row.TimeGroup).OrderBy(row => row.Key))
        {
            foreach (var pair in time.OrderBy(row => row.AllianceId).Chunk(2))
            {
                if (pair.Length != 2) continue;
                var left = pair[0].AllianceId;
                var right = pair[1].AllianceId;
                var members = new List<DominationSideMember>();
                foreach (var alliance in new[] { left, right })
                {
                    members.AddRange((await directory.MembersAsync(alliance, token)).Where(row => row.Membership.Role != AllianceRole.Applicant)
                        .Select(row => new DominationSideMember(row.Membership.AccountId, row.Membership.Generation, alliance,
                            PlayerProfile.Nickname(row.Membership.AccountId, row.Nickname))));
                }
                var state = new DominationGameState
                {
                    Group = matches.Count + 1,
                    Members = members.ToArray(),
                    Areas = content.Domination.Areas.Values.ToDictionary(row => row.Id, row =>
                        new DominationAreaControl(row.Id == opening[0].Id ? left : row.Id == opening[1].Id ? right : 0,
                            season.Schedule[time.Key][0].StartsAt)),
                };
                var match = new AllianceDominationMatch
                {
                    Season = season.Id, TimeGroup = time.Key, FirstAllianceId = left, SecondAllianceId = right,
                    StateJson = JsonSerializer.Serialize(state),
                };
                directory.Add(match);
                matches.Add(match);
            }
        }
        return matches.ToArray();
    }

    private async Task<DominationGameView> ReadGameAsync(IAllianceDirectory directory, DominationSeason season,
        AllianceDominationMatch match, long now, CancellationToken token)
    {
        var schedule = season.Schedule[match.TimeGroup];
        var sides = await directory.MatchAlliancesAsync([match.FirstAllianceId, match.SecondAllianceId], token);
        var state = JsonSerializer.Deserialize<DominationGameState>(match.StateJson)!;
        var closed = state.ClosedPhases.Count;
        foreach (var phase in schedule.Where(phase => phase.Number > closed && now >= phase.EndsAt))
        {
            state.ClosedPhases.Add(new(phase.Number, sides.Select(side =>
            {
                var areas = state.Areas.Where(row => row.Value.AllianceId == side.Id).Select(row => content.Domination.Areas[row.Key]).ToArray();
                return new DominationSidePhase(side.Id, areas.Length, areas.Sum(row => row.Points));
            }).ToArray()));
        }

        var ranks = sides.Select(side => new DominationSideRank(side.Id, side.Name, side.Emblem,
                state.ClosedPhases.SelectMany(phase => phase.Sides).Where(result => result.AllianceId == side.Id).Sum(result => result.Points),
                0, state.Outcomes.Count(row => row.AllianceId == side.Id && row.Result == 1)))
            .OrderByDescending(row => row.Points).ThenBy(row => row.AllianceId)
            .Select((row, index) => row with { Rank = index + 1 }).ToArray();
        if (state.ClosedPhases.Count != closed)
        {
            if (state.ClosedPhases.Count == schedule.Length)
            {
                foreach (var rank in ranks)
                {
                    if (content.Domination.RankPrize(rank.Rank, rank.Points) is not { } prize) continue;
                    var alliance = sides.Single(row => row.Id == rank.AllianceId);
                    alliance.LevelExperience = checked(alliance.LevelExperience + prize.Experience);
                    alliance.ShopExperience = checked(alliance.ShopExperience + prize.ShopExperience);
                }
            }
            Save(match, state);
        }
        return new(match, sides, state, content.Domination, schedule, ranks,
            schedule.FirstOrDefault(phase => phase.StartsAt <= now && now < phase.EndsAt));
    }

    public Task<JsonObject?> DefendAsync(AccountSession session, int area, int order, int[] first, int[] second,
        string? fingerprint, Func<AllianceDominationLobby, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, directory, receipts, _, now, cancel) =>
        {
            var key = Receipt("defense", fingerprint);
            if (key is not null && await receipts.FindAsync(key, cancel) is { } prior)
                return JsonNode.Parse(prior.ValueJson)!.AsObject();
            var lobby = await LobbyAsync(account, directory, receipts, now, cancel);
            if (lobby.Game is not { } game || lobby.Alliance.Alliance is not { } own ||
                !game.State.Areas.TryGetValue(area, out var owner) || owner.AllianceId != own.Id ||
                Heroes(account, first) is not { } firstHeroes || Heroes(account, second) is not { } secondHeroes)
                return null;
            var guards = game.State.Guards;
            var previous = guards.FindIndex(guard => guard.Area == area && guard.Order == order);
            if (previous >= 0 && (guards[previous].AccountId != account.Id || guards[previous].Generation != account.Generation))
                return null;
            if (previous >= 0) guards.RemoveAt(previous);
            if (firstHeroes.Count + secondHeroes.Count > 0)
                guards.Add(new(area, order, own.Id, account.Id, account.Generation,
                    firstHeroes.ToJsonString(), secondHeroes.ToJsonString()));
            Save(game.Match, game.State);
            return Record(receipts, key, respond(lobby, now));
        }, token);

    public Task<JsonObject?> StartAttackAsync(AccountSession session, DominationBattleStart request, string? fingerprint,
        Func<AllianceDominationLobby, DominationStarted, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, directory, receipts, runs, now, cancel) =>
        {
            var key = Receipt("attack-start", fingerprint);
            if (key is not null && await runs.FindStartAsync(key, cancel) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!["start"]!.AsObject();
            var lobby = await LobbyAsync(account, directory, receipts, now, cancel);
            if (lobby.Game is not { LivePhase: not null } game || lobby.Alliance.Alliance is not { } own ||
                !game.State.Areas.TryGetValue(request.Area, out var owner) || owner.AllianceId != request.TargetAlliance ||
                owner.AllianceId == own.Id || Heroes(account, request.First) is null || Heroes(account, request.Second) is null)
                return null;
            var area = content.Domination.Areas[request.Area];
            if (!area.Adjacent.Any(neighbor => game.State.Areas[neighbor].AllianceId == own.Id)) return null;
            var guard = game.State.Guards.SingleOrDefault(defender => defender.Area == request.Area && defender.Order == request.Order &&
                defender.AllianceId == request.TargetAlliance && defender.AccountId == request.TargetPlayer);
            if (owner.AllianceId != 0 ? guard is null : !area.NpcOrders.Contains(request.Order)) return null;
            string gameKey;
            do
                gameKey = Random.Shared.Next(1, int.MaxValue).ToString(CultureInfo.InvariantCulture);
            while (await runs.FindAsync(gameKey, cancel) is not null);
            var stored = new StoredDominationStart(lobby.Season.Id, game.Match.FirstAllianceId, own.Id, request);
            var level = game.Sides.FirstOrDefault(side => side.Id == request.TargetAlliance) is { } opponent
                ? content.Level(opponent.LevelExperience) : 0;
            var response = respond(lobby, new(gameKey, area.Stage, request, guard, level), now);
            runs.Add(new StoryRun
            {
                GameKey = gameKey, StageId = area.Stage, ValueJson = new JsonObject
                    { [DominationRunField] = JsonSerializer.SerializeToNode(stored), ["start"] = response.DeepClone() }.ToJsonString(),
            }, key);
            return response;
        }, token);

    public Task<JsonObject?> FinishAttackAsync(AccountSession session, string gameKey, int result, string? health,
        Func<Account, AllianceDominationLobby, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, directory, receipts, runs, now, cancel) =>
        {
            if (await runs.FindAsync(gameKey, cancel) is not { } run || JsonNode.Parse(run.ValueJson) is not JsonObject saved ||
                saved[DominationRunField]?.Deserialize<StoredDominationStart>() is not { } start)
                return null;
            var lobby = await LobbyAsync(account, directory, receipts, now, cancel);
            if (saved["finish"] is JsonObject replay)
            {
                var current = respond(account, lobby, now);
                var desc = current["desc"]!.AsObject();
                foreach (var field in replay["desc"]!.AsObject())
                    if (!desc.ContainsKey(field.Key)) desc[field.Key] = field.Value?.DeepClone();
                return current;
            }
            if (lobby.Game is not { } game || start.Season != lobby.Season.Id || game.Match.FirstAllianceId != start.PairId ||
                lobby.Alliance.Alliance?.Id != start.AllianceId || lobby.Alliance.Membership is not { } member)
                return null;

            var attack = start.Attack;
            game.State.Outcomes.Add(new(start.AllianceId, account.Id, account.Generation, attack.Area, attack.Order,
                attack.TargetAlliance, attack.TargetPlayer, result, now, health));
            if (result == 1 && game.State.ClosedPhases.Count < game.Schedule.Length &&
                game.State.Areas[attack.Area].AllianceId == attack.TargetAlliance)
            {
                var guards = game.State.Guards;
                var cleared = attack.TargetAlliance == 0 ||
                    guards.RemoveAll(guard => guard.Area == attack.Area && guard.AllianceId == attack.TargetAlliance &&
                        guard.AccountId == attack.TargetPlayer && guard.Order == attack.Order) > 0 &&
                    !guards.Any(guard => guard.Area == attack.Area && guard.AllianceId == attack.TargetAlliance);
                if (cleared)
                {
                    game.State.Areas[attack.Area] = new(start.AllianceId, now);
                    guards.RemoveAll(guard => guard.Area == attack.Area);
                }
            }
            var attempts = game.RewardProgress(member, now).Attempts;
            if (content.Domination.ParticipationRewards.SingleOrDefault(row => row.Count == attempts) is { } participation)
                QueueBattleRewards(account, participation.Rewards, AttemptMailSource, now);
            Save(game.Match, game.State);
            var response = respond(account, lobby, now);
            saved["finish"] = response.DeepClone();
            run.ValueJson = saved.ToJsonString();
            return response;
        }, token);

    public Task<JsonObject?> ClaimAsync(AccountSession session, bool final, string? fingerprint,
        Func<Account, AllianceDominationLobby, DominationReward, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, directory, receipts, _, now, cancel) =>
        {
            var requestKey = Receipt(final ? "final-request" : "phase-request", fingerprint);
            if (requestKey is not null && await receipts.FindAsync(requestKey, cancel) is { } cached)
                return JsonNode.Parse(cached.ValueJson)!.AsObject();
            var lobby = await LobbyAsync(account, directory, receipts, now, cancel);
            if (lobby.Game is not { } game || lobby.Alliance.Alliance is not { } own ||
                !game.State.Members.Any(member => member.AllianceId == own.Id && member.AccountId == account.Id &&
                    member.Generation == account.Generation))
                return respond(account, lobby, new(final, false, null, []), now);
            var phase = game.State.ClosedPhases.LastOrDefault();
            var rank = game.Ranks.Single(row => row.AllianceId == own.Id);
            var held = phase?.Sides.Single(row => row.AllianceId == own.Id).Areas ?? 0;
            var reward = final
                ? phase?.Number == game.Schedule.Length ? content.Domination.RankPrize(rank.Rank, rank.Points)?.Reward : null
                : phase is not null ? content.Domination.OccupyRewards.FirstOrDefault(row => row.Areas <= held)?.Reward : null;
            var key = RewardKey(game.Match, final ? null : phase?.Number);
            if (await receipts.FindAsync(key, cancel) is not null)
                return respond(account, lobby, new(final, false, null, []), now);
            WarReward[] contribution = [];
            if (final && phase?.Number == game.Schedule.Length && !lobby.ContributionRewardClaimed)
            {
                var wins = game.RewardProgress(lobby.Alliance.Membership!, now).Wins;
                var tier = content.Domination.ContributionRewards.LastOrDefault(row => row.Count <= wins);
                if (tier is not null && QueueBattleRewards(account, tier.Rewards, ContributionMailSource, now))
                {
                    contribution = tier.Rewards;
                    lobby = lobby with { ContributionRewardClaimed = true };
                }
            }
            var items = reward is not null ? alliances.Grant(account, [reward], now) : [];
            if (reward is not null)
            {
                if (final) lobby = lobby with { FinalRewardClaimed = true };
                else lobby = lobby with { LastPhaseReward = phase!.Number };
            }
            var response = respond(account, lobby, new(final, reward is not null, reward, items, contribution), now);
            if (reward is not null) Record(receipts, key, response);
            if (contribution.Length > 0) Record(receipts, ContributionKey(game.Match), response);
            if (reward is null && contribution.Length == 0) return response;
            return Record(receipts, requestKey, response);
        }, token);

    private bool QueueBattleRewards(Account account, WarReward[] rewards, int source, long now)
    {
        var attachments = rewards.Select(row => new MailReward(row.Type, row.Value, row.Quantity)).ToArray();
        if (attachments.Length == 0 || !attachments.All(mailbox.SupportsShopReward)) return false;
        foreach (var attachment in attachments)
        {
            if (attachment.Type == 300) mailbox.QueueRandom(account, source, now, int.MaxValue, attachment.Value);
            else mailbox.QueueNormal(account, source, now, int.MaxValue, attachment);
        }
        return true;
    }

    public Task<JsonObject?> RanksAsync(AccountSession session, Func<DominationSideRank[], long, JsonObject> respond,
        CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (_, directory, _, _, now, cancel) =>
        {
            var season = DominationSeason.At(now, content.DominationTimers);
            var matches = await LoadMatchesAsync(directory, season, now, cancel);
            var ranks = new List<DominationSideRank>();
            foreach (var match in matches)
                ranks.AddRange((await ReadGameAsync(directory, season, match, now, cancel)).Ranks);
            return respond(ranks.OrderByDescending(row => row.Points).ThenBy(row => row.AllianceId)
                .Select((row, index) => row with { Rank = index + 1 }).ToArray(), now);
        }, token);

    private static JsonArray? Heroes(Account account, int[] groups)
    {
        var heroes = account.Characters.Select(character =>
        {
            var details = JsonNode.Parse(character.DetailsJson)!.AsObject();
            details["id"] = character.CharacterId;
            details["lv"] = character.Level;
            details["exp"] = character.Experience;
            return details;
        }).GroupBy(hero => (int?)hero["gid"] ?? 0).ToDictionary(group => group.Key, group => group.First());
        var chosen = groups.Where(group => group > 0).Select(group => heroes.GetValueOrDefault(group)).ToArray();
        return chosen.Any(hero => hero is null) ? null : new JsonArray(chosen);
    }

    private static void Save(AllianceDominationMatch match, DominationGameState state) =>
        match.StateJson = JsonSerializer.Serialize(state);

    private static string? Receipt(string operation, string? fingerprint) =>
        fingerprint is null ? null : $"alliance-domination:{operation}:{fingerprint}";

    private static string RewardKey(AllianceDominationMatch match, int? phase)
    {
        var kind = phase is null ? "final" : FormattableString.Invariant($"phase:{phase}");
        return $"alliance-domination:reward:{match.Season}:{match.FirstAllianceId}:{kind}";
    }

    private static string ContributionKey(AllianceDominationMatch match) =>
        $"alliance-domination:contribution:{match.Season}:{match.FirstAllianceId}";

    private static JsonObject Record(IHeroGrowthReceiptStore receipts, string? key, JsonObject response)
    {
        if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
        return response;
    }
}
