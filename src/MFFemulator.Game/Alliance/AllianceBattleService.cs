using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Alliance;

public sealed record AllianceBattleCalendar(int Group, int Chapter, long GroupStart, long NextGroup,
    long NextReset, int GroupDays)
{
    private const int SecondsPerDay = 86_400;
    private const int GroupLength = 28;
    private const long ObservedGroupStart = 1_788_447_600;
    private const long ObservedWeeklyReset = 1_789_693_200;

    // The recorded group 1 and reset times anchor the local three-group rotation.
    public static AllianceBattleCalendar At(long now)
    {
        var groupLength = GroupLength * SecondsPerDay;
        var groupStart = now - Mod(now - ObservedGroupStart, groupLength);
        var days = (int)((now - groupStart) / SecondsPerDay);
        var completedGroups = Math.Max(0, (groupStart - ObservedGroupStart) / groupLength);
        var group = (int)(completedGroups % 3) + 1;
        return new(group, days + 1, groupStart, groupStart + groupLength, WeekStart(now) + WeekLength, GroupLength);
    }

    internal const int WeekLength = 7 * SecondsPerDay;

    internal static long WeekStart(long time) => time - Mod(time - ObservedWeeklyReset, WeekLength);

    private static long Mod(long value, int period) => (value % period + period) % period;
}

public sealed record AllianceBattleModeState(int Count, long Score, int Step, int[] Heroes, int? Preset);
public sealed record AllianceBattleRank(long AccountId, string Nickname, string AllianceName, string Emblem, long Score);
public sealed record AllianceBattleLobby(AllianceView Alliance, AllianceBattleCalendar Calendar,
    IReadOnlyDictionary<AllianceBattleMode, AllianceBattleModeState> Modes, IReadOnlyList<AllianceBattleRank> Ranks,
    AllianceWeeklyRanks Weekly);
public sealed record AllianceBattleStart(long AllianceId, AllianceBattleMode Mode, int[] Heroes, int? TrainingChapter);
public sealed record AllianceBattleStarted(string? GameKey, AllianceBattleStage Stage, AllianceMob[] Mobs, int[] Heroes, bool Training);
public sealed record AllianceBattleFinish(long AllianceId, string GameKey, int Stage, AllianceBattleMode Mode,
    long Score, int? Step, int? Preset);
public sealed record AllianceBattleFinished(AllianceView Alliance, AllianceBattleMode Mode, long PreviousScore,
    long CalculatedScore, AllianceBattleModeState State, IReadOnlyList<WarReward> Rewards, IReadOnlyList<AccountItem> Items,
    AllianceWeeklyRanks Weekly, int FuturePassPoints = 0);

public sealed partial class AllianceBattleService(IAllianceAccountStore accounts, AllianceService allianceService, AllianceContent content,
    MailboxService mailbox, FuturePassService? futurePass = null)
{
    public const string ScoreFragment = "allianceBattle";
    private const string RunField = "allianceBattleRun";
    private static readonly AllianceBattleModeState Empty = new(0, 0, 0, [], null);

    public Task<T?> LobbyAsync<T>(AccountSession session, Func<Account, AllianceBattleLobby, long, T> respond,
        CancellationToken token) where T : class =>
        accounts.ExecuteAllianceAsync<T>(session, async (account, directory, _, _, now, cancel) =>
        {
            var view = await allianceService.ViewAsync(directory, account.Id, null, cancel);
            var calendar = AllianceBattleCalendar.At(now);
            var modes = Modes(account, view.Alliance?.Id ?? 0, now);
            var participants = calendar.Chapter % 7 == 3 ? await directory.BattleParticipantsAsync(cancel) : [];
            var ranks = participants.Select(participant =>
            {
                var state = JsonNode.Parse(participant.ScoreHistory)?[DayKey(participant.AllianceId, AllianceService.DayStart(now))];
                var score = state?[ModeKey(AllianceBattleMode.Relay)]?.Deserialize<AllianceBattleModeState>()?.Score ?? 0;
                return new AllianceBattleRank(participant.AccountId, PlayerProfile.Nickname(participant.AccountId, participant.Nickname),
                    participant.Name, participant.Emblem, score);
            }).Where(rank => rank.Score > 0).OrderByDescending(rank => rank.Score).ThenBy(rank => rank.AccountId).ToArray();
            var weekly = await ReadWeeklyAsync(directory, now, cancel);
            return respond(account, new(view, calendar, modes, ranks, weekly), now);
        }, token);

    public Task<JsonObject?> StartAsync(AccountSession session, AllianceBattleStart request, string? fingerprint,
        Func<Account, AllianceBattleStarted, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, directory, _, runs, now, cancel) =>
        {
            var view = await allianceService.ViewAsync(directory, account.Id, request.AllianceId, cancel);
            if (view.Alliance is null || !AllianceService.IsMember(view.Membership, view.Alliance)) return null;

            var calendar = AllianceBattleCalendar.At(now);
            if (!content.Stages.TryGetValue((calendar.Group, request.TrainingChapter ?? calendar.Chapter, request.Mode), out var stage))
                return null;
            var mobs = content.Mobs[stage.Stage];
            if (request.TrainingChapter is not null)
                return respond(account, new(null, stage, mobs, request.Heroes, true), now);

            var key = fingerprint is null ? null : $"alliance:battle:start:{fingerprint}";
            if (key is not null && await runs.FindStartAsync(key, cancel) is { } replay)
                return JsonNode.Parse(replay.ValueJson)!["start"]!.AsObject();
            if (content.RetryGold.TryGetValue(request.Mode, out var price))
                CurrencyChanges.Spend(account, "gcoin", price);
            string gameKey;
            do
            {
                gameKey = RandomNumberGenerator.GetInt32(1, int.MaxValue).ToString(CultureInfo.InvariantCulture);
            }
            while (await runs.FindAsync(gameKey, cancel) is not null);

            var response = respond(account, new(gameKey, stage, mobs, request.Heroes, false), now);
            var started = new StoredStart(request.AllianceId, request.Mode, request.Heroes, AllianceService.DayStart(now));
            runs.Add(new StoryRun
            {
                GameKey = gameKey, StageId = stage.Stage, ValueJson = new JsonObject
                {
                    [RunField] = JsonSerializer.SerializeToNode(started), ["start"] = response.DeepClone(),
                }.ToJsonString(),
            }, key);
            return response;
        }, token);

    public Task<JsonObject?> FinishAsync(AccountSession session, AllianceBattleFinish request,
        Func<Account, AllianceBattleFinished, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, directory, _, runs, now, cancel) =>
        {
            if (await runs.FindAsync(request.GameKey, cancel) is not { } run || run.StageId != request.Stage ||
                JsonNode.Parse(run.ValueJson) is not JsonObject saved ||
                saved[RunField]?.Deserialize<StoredStart>() is not { } start ||
                start.AllianceId != request.AllianceId || start.Mode != request.Mode)
                return null;
            if (saved["finish"] is JsonObject prior) return FuturePassService.ReplaySettlement(prior);

            var view = await allianceService.ViewAsync(directory, account.Id, request.AllianceId, cancel);
            if (view.Alliance is null || !AllianceService.IsMember(view.Membership, view.Alliance)) return null;
            var mode = BaseMode(start.Mode);
            var fragment = AccountProgressFragments.Read(account, ScoreFragment) as JsonObject ?? new JsonObject();
            var day = DayState(fragment, start.AllianceId, start.Day);
            var modeKey = ModeKey(mode);
            var baseline = day[modeKey]?.Deserialize<AllianceBattleModeState>() ?? Empty;
            var earned = content.ScoreRewards[request.Stage].Where(row => row.Score > baseline.Score && row.Score <= request.Score)
                .OrderBy(row => row.Score).Select(row => row.Reward).ToArray();
            var ready = earned.Where(allianceService.CanGrant).ToArray();
            var deferred = earned.Where(reward => !allianceService.CanGrant(reward)).ToArray();
            var items = allianceService.Grant(account, ready, now);
            var result = new AllianceBattleModeState(checked(baseline.Count + 1), Math.Max(request.Score, baseline.Score),
                Math.Max(request.Step ?? 0, baseline.Step), start.Heroes, request.Preset);
            day[modeKey] = JsonSerializer.SerializeToNode(result);
            AccountProgressFragments.Save(account, ScoreFragment, fragment);
            var passPoints = 0;
            if (mode is AllianceBattleMode.Normal or AllianceBattleMode.Relay)
            {
                DailyAchievementEvents.Record(account, DailyAchievementActivity.AllianceBattlePlayed);
                passPoints = futurePass?.RecordStage(account, 15, now) ?? 0;
            }
            AchievementEvent.Record(account, AchievementActivity.AllianceBattle, (int)mode);

            var round = new CompletedBattle(account.Id, account.Generation, start.AllianceId, start.Day,
                now, mode, request.Score, PlayerProfile.Nickname(account));
            var weekly = await ReadWeeklyAsync(directory, now, cancel, round);
            var response = respond(account, new(view, mode, baseline.Score, request.Score, result, ready, items, weekly, passPoints), now);
            if (deferred.Length != 0) saved["earnedPendingRewardDefinitions"] = JsonSerializer.SerializeToNode(deferred);
            saved["finish"] = response.DeepClone();
            run.ValueJson = saved.ToJsonString();
            return response;
        }, token);

    private static JsonObject DayState(JsonObject state, long allianceId, long day)
    {
        var key = DayKey(allianceId, day);
        if (state[key] is JsonObject data) return data;
        var created = new JsonObject();
        state[key] = created;
        return created;
    }

    private static IReadOnlyDictionary<AllianceBattleMode, AllianceBattleModeState> Modes(Account account, long allianceId, long now)
    {
        var state = AccountProgressFragments.Read(account, ScoreFragment)?[DayKey(allianceId, AllianceService.DayStart(now))] as JsonObject;
        return new[] { AllianceBattleMode.Normal, AllianceBattleMode.Extreme, AllianceBattleMode.Legend, AllianceBattleMode.Relay }
            .ToDictionary(mode => mode, mode => state?[ModeKey(mode)]?.Deserialize<AllianceBattleModeState>() ?? Empty);
    }

    private static AllianceBattleMode BaseMode(AllianceBattleMode mode) => mode switch
    {
        AllianceBattleMode.NormalRetry => AllianceBattleMode.Normal,
        AllianceBattleMode.ExtremeRetry => AllianceBattleMode.Extreme,
        AllianceBattleMode.LegendRetry => AllianceBattleMode.Legend,
        AllianceBattleMode.RelayRetry => AllianceBattleMode.Relay,
        _ => mode,
    };

    public static AllianceBattleMode RetryMode(AllianceBattleMode mode) => mode switch
    {
        AllianceBattleMode.Normal => AllianceBattleMode.NormalRetry,
        AllianceBattleMode.Extreme => AllianceBattleMode.ExtremeRetry,
        AllianceBattleMode.Legend => AllianceBattleMode.LegendRetry,
        AllianceBattleMode.Relay => AllianceBattleMode.RelayRetry,
        _ => mode,
    };

    internal static string ModeKey(AllianceBattleMode mode) => ((int)mode).ToString(CultureInfo.InvariantCulture);
    private static string DayKey(long allianceId, long day) => FormattableString.Invariant($"{allianceId}:{day}");
    private sealed record StoredStart(long AllianceId, AllianceBattleMode Mode, int[] Heroes, long Day);
}
