using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.WorldBoss;

public sealed record RaidDeck(int Number, int[] Heroes, int[] Helpers, int Dealer, int Buff);
public sealed record RaidStart(int RaidId, int[] Heroes, int[] Helpers, string? RequestIdentity, bool Challenge = false);
public sealed record RaidStarted(WorldBossStage Stage, string GameKey, int ContinueRemaining);
public sealed record RaidStageState(WorldBossStage Stage, bool Active, bool Cleared, bool Achievement, bool StageCondition,
    IReadOnlyList<int>? AbilityGroups, bool Open = true);
public sealed record RaidMaster(int Group, int Level, long Points, int? Score);
public sealed record RaidMissionState(int Id, int Count, int Status);
public sealed record RaidMissionReward(IReadOnlyList<WarReward> Rewards, IReadOnlyList<AccountItem> Items, bool Mailed);
public sealed record RaidUnlockResult(RaidLobby Lobby, bool Paid, IReadOnlyList<RaidMissionState> Missions,
    IReadOnlyList<RaidMissionReward> Rewards);
public sealed record RaidRewardResult(IReadOnlyList<WarReward> Rewards, IReadOnlyList<AccountItem> Items, int MailFlag);
public sealed record RaidScore(int? Growth, int? Conquest)
{
    internal int? Total => Conquest is { } conquest ? (int)Math.Min(int.MaxValue, (long)conquest + (Growth ?? 0)) : null;
}

public sealed record RaidFinish(bool Won, RaidLobby Lobby, RaidRewardResult First, RaidRewardResult Normal,
    RaidRewardResult Daily, RaidRewardResult Master, RaidScore Score,
    IReadOnlyList<RaidMissionState> Missions, IReadOnlyList<RaidPotentialProgress> Potential, StageCollectionDrop? Collection,
    int FuturePassPoints = 0);
public sealed record RaidDailyBoss(int Type, int Group, IReadOnlyList<int> Candidates);
public sealed record RaidDailyChange(int Type, int Group, int CostCount, IReadOnlyList<int> History);
public sealed record RaidBonusClaim(int Count, WarReward? Reward);
public sealed record RaidLobby(IReadOnlyList<RaidStageState> Stages, IReadOnlyList<RaidMaster> Masters, long Points,
    int Level, int DailyCount, int DailyLimit, IReadOnlyList<int> Used, IReadOnlyList<int> LegendUsed,
    IReadOnlyList<RaidDailyBoss> Today, int RerollCount, int BonusCount, int BestDifficulty);

public sealed partial class WorldBossService(IStoryAccountStore battles, IAccountReceiptStore receipts,
    WorldBossContent content, MailboxService mailbox, RewardInventory inventory, WorldBossPotentialService potential,
    HigherGrowthContent higher, StageCollectionService collections, Func<int, int>? draw = null, FuturePassService? futurePass = null,
    TimedActivityContent? timedActivities = null)
{
    public const string Progress = "worldBoss";
    public const string RunField = "worldBossRaidId";
    private readonly int[] beginnerOrder = content.Stages.Values.Where(stage => stage.Type == 0)
        .OrderBy(stage => stage.StageId).Select(stage => stage.RaidId).ToArray();

    public WorldBossStage? FindStage(int raid) => content.Stages.GetValueOrDefault(raid);

    public int DeckLength => content.DeckLength;

    public RaidScore PracticeScore(Account account, WorldBossStage stage, int? remainingTime, int[]? heroes) =>
        CalculateScore(stage, remainingTime, heroes is null ? null : OwnedTeam(account, heroes));

    public IReadOnlyList<RaidDeck> Deck(Account account, int group) =>
        Read(account)["decks"]?[Key(group)]?.Deserialize<RaidDeck[]>() ?? [];

    public RaidLobby Lobby(Account account, long now) => Lobby(account, Read(account), now);

    public IReadOnlyList<RaidMissionState> MissionStates(Account account)
    {
        var progress = Read(account);
        var heroes = HeroState(account);
        return content.Missions.SelectMany(group => group).Select(mission => ReadMission(progress, heroes, mission))
            .Where(row => row.Count > 0 || row.Status != 0).ToArray();
    }

    public Task<JsonObject?> SaveDeckAsync(AccountSession session, int group, IReadOnlyList<RaidDeck> deck, string? request,
        Func<Account, IReadOnlyList<RaidDeck>, long, JsonObject> respond, CancellationToken token) =>
        receipts.ExecuteGrowthAsync(session, async (account, book, now, cancellation) =>
        {
            var identity = request is null ? null : "world-boss-deck:" + request;
            if (identity is not null && await book.FindAsync(identity, cancellation) is { } existing)
                return JsonNode.Parse(existing.ValueJson)!.AsObject();
            var progress = Read(account);
            Object(progress, "decks")[Key(group)] = JsonSerializer.SerializeToNode(deck);
            AccountProgressFragments.Save(account, Progress, progress);
            var response = respond(account, deck, now);
            if (identity is not null) book.Add(new HeroGrowthReceipt { RequestKey = identity, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    public Task<JsonObject?> StartAsync(AccountSession session, RaidStart request,
        Func<Account, RaidStarted, long, JsonObject> respond, CancellationToken token) =>
        battles.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, cancellation) =>
        {
            if (!content.Stages.TryGetValue(request.RaidId, out var stage) || stage.Type == 3) return null;
            var identity = request.RequestIdentity is { } key ? "world-boss:" + key : null;
            if (identity is not null && await runs.FindStartAsync(identity, cancellation) is { } existing)
                return JsonNode.Parse(existing.ValueJson)!["start"]!.AsObject();
            string gameKey;
            do { gameKey = Key(RandomNumberGenerator.GetInt32(1, int.MaxValue)); }
            while (await runs.FindAsync(gameKey, cancellation) is not null);
            var progress = Read(account);
            var continueRemaining = StartContinue(account, progress, stage, gameKey, request.Challenge, now);
            var response = respond(account, new(stage, gameKey, continueRemaining), now);
            var value = new JsonObject { [RunField] = stage.RaidId, ["start"] = response.DeepClone(),
                ["heroes"] = JsonSerializer.SerializeToNode(request.Heroes),
                ["helpers"] = JsonSerializer.SerializeToNode(request.Helpers), ["challenge"] = request.Challenge,
                ["team"] = JsonSerializer.SerializeToNode(OwnedTeam(account, request.Heroes)) };
            runs.Add(new StoryRun { GameKey = gameKey, StageId = stage.StageId, ValueJson = value.ToJsonString() }, identity);
            return response;
        }, token);

    public Task<JsonObject?> FinishAsync(AccountSession session, string gameKey, bool won, int? seconds, int? health, int? remainingTime,
        Func<Account, RaidFinish, long, JsonObject> respond, CancellationToken token) =>
        battles.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, cancellation) =>
        {
            if (await runs.FindAsync(gameKey, cancellation) is not { } run) return null;
            var snapshot = JsonNode.Parse(run.ValueJson)!.AsObject();
            if ((int?)snapshot[RunField] is not { } raid || !content.Stages.TryGetValue(raid, out var stage) ||
                stage.StageId != run.StageId) return null;
            if (snapshot["finish"] is JsonObject previous)
            {
                var replay = FuturePassService.ReplaySettlement(previous);
                return timedActivities is null ? replay : TimedActivities.RefreshReplay(account, timedActivities, now, replay);
            }

            var progress = Read(account);
            var ended = EndContinue(progress, raid, gameKey);
            var firstRewards = new RewardDelivery();
            var normalRewards = new RewardDelivery();
            var dailyRewards = new RewardDelivery();
            var masterRewards = new RewardDelivery();
            StageCollectionDrop? collection = null;
            RaidScore score = new(null, null);
            RaidMissionState[] missionChanges = [];
            IReadOnlyList<RaidPotentialProgress> potentialChanges = [];
            var passPoints = 0;
            DailyAchievementEvents.Record(account, DailyAchievementActivity.WorldBossPlayed);
            if (stage.Type == content.UltimateType || content.IsLegendOrMythic(stage))
                DailyAchievementEvents.Record(account, DailyAchievementActivity.WorldBossUltimatePlayed);
            if (won)
            {
                DailyAchievementEvents.Record(account, DailyAchievementActivity.WorldBossCleared);
                if (content.IsLegendOrMythic(stage))
                    DailyAchievementEvents.Record(account, DailyAchievementActivity.LegendWorldBossCleared);
                AchievementEvent.Record(account, AchievementActivity.ClearWorldBoss, stage.Group, stage.Type);
                AchievementEvent.Record(account, AchievementActivity.ClearStage, stage.StageId);
                if (health is 100)
                    AchievementEvent.Record(account, AchievementActivity.WorldBossHealthClear, health, stage.Type);
                var clears = StoryClearProgress.Project(account);
                var first = !StoryClearProgress.HasCleared(clears, stage.StageId);
                var day = Today(progress, now);
                var daily = DailyBosses(StageStates(account, progress), day, now);
                var isToday = daily.Any(row =>
                    row.Type == content.DailyType(stage) && row.Group == stage.Group);
                RememberToday(day, daily);
                if (day.Parent is null) progress["day"] = day;
                StoryClearProgress.RecordClear(account, clears, stage.StageId, 0);
                var heroes = ReadIds(snapshot["heroes"]);
                var helpers = ReadIds(snapshot["helpers"]);
                var team = snapshot["team"]?.Deserialize<long[]>() ?? OwnedTeam(account, heroes);
                score = CalculateScore(stage, remainingTime, team);
                if (score.Total is { } total) RecordBest(progress, stage.Group, total, team);
                if (IsRewarded(day, (bool?)snapshot["challenge"] == true))
                {
                    if (content.DailyType(stage) != 0)
                        AchievementEvent.Record(account, AchievementActivity.ClearWorldBossEvent);
                    day["count"] = checked(((int?)day["count"] ?? 0) + 1);
                    var usedKey = content.IsLegendOrMythic(stage) ? "legendUsed" : "used";
                    var used = ReadIds(day[usedKey]).Concat(heroes).Where(hero => hero > 0).Distinct().ToArray();
                    day[usedKey] = JsonSerializer.SerializeToNode(used);
                    potentialChanges = potential.Award(account, stage, heroes, helpers);
                    AwardOrdinary(account, progress, stage, isToday, normalRewards, dailyRewards, now);
                    AwardExperience(account, progress, stage, isToday, masterRewards, now);
                    collection = collections.RollClear(account, stage.StageId, stage.StageType, now);
                    passPoints = futurePass?.RecordStage(account, stage.StageType, now) ?? 0;
                }
                AdvanceBeginner(progress, stage);
                missionChanges = RecordMissions(progress, stage, seconds, health,
                    heroes.Concat(helpers).ToHashSet());
                if (first)
                {
                    foreach (var row in content.Rewards[(stage.RewardGroup, 1)])
                        Deliver(account, new(row.Type, row.Value, 1), firstRewards, now, byMail: true);
                }
            }
            if (won || ended) AccountProgressFragments.Save(account, Progress, progress);
            var response = respond(account, new(won, Lobby(account, progress, now), firstRewards.Result(), normalRewards.Result(),
                dailyRewards.Result(), masterRewards.Result(), score, missionChanges, potentialChanges, collection, passPoints), now);
            if (timedActivities is not null) TimedActivities.ApplyEvents(account, timedActivities, now, response);
            snapshot["finish"] = response.DeepClone();
            run.ValueJson = snapshot.ToJsonString();
            return response;
        }, token);

    public Task<JsonObject?> CompleteMissionsAsync(AccountSession session, int raid, bool paid, string? request,
        Func<Account, RaidUnlockResult, long, JsonObject> respond, CancellationToken token) =>
        receipts.ExecuteGrowthAsync(session, async (account, book, now, cancellation) =>
        {
            var identity = request is null ? null : "world-boss-mission:" + request;
            if (identity is not null && await book.FindAsync(identity, cancellation) is { } existing)
                return JsonNode.Parse(existing.ValueJson)!.AsObject();
            if (!content.Stages.TryGetValue(raid, out var stage) || stage.Unlock != RaidUnlock.Mission) return null;
            var progress = Read(account);
            var heroStates = HeroState(account);
            var missions = content.Missions[stage.Requirement].Select(mission =>
                (Rule: mission, State: ReadMission(progress, heroStates, mission))).ToArray();
            var changed = new List<RaidMissionState>();
            var rewards = new List<RaidMissionReward>();
            var unfinished = missions.Count(mission => mission.State.Status == 0);
            var price = (long)stage.UnlockPrice * unfinished;
            var grantable = missions.Where(mission => mission.State.Status < 2).SelectMany(mission => mission.Rule.Rewards)
                .All(reward => reward.Type == 300 ? reward.Quantity == 1 && mailbox.SupportsRandomPool(reward.Value) :
                    reward.Quantity > 0 && inventory.CanGrantFixed(reward.Type, reward.Value));
            var canComplete = grantable && (unfinished == 0 || paid && CurrencyChanges.TrySpendCrystals(account, price));
            if (canComplete)
            {
                foreach (var (rule, state) in missions.Where(row => row.State.Status < 2))
                {
                    var items = new List<AccountItem>();
                    var granted = new List<WarReward>();
                    var mailed = false;
                    foreach (var reward in rule.Rewards)
                    {
                        if (reward.Type == 300)
                        {
                            mailbox.QueueRandom(account, 1, now, int.MaxValue, reward.Value);
                            mailed = true;
                        }
                        else items.AddRange(inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity));
                        granted.Add(reward);
                    }
                    Object(Object(progress, "missions"), Key(rule.Id))["claimed"] = true;
                    changed.Add(new(rule.Id, rule.Target, 2));
                    rewards.Add(new(granted, items, mailed));
                }
                AccountProgressFragments.Save(account, Progress, progress);
            }
            var response = respond(account, new(Lobby(account, progress, now), paid, changed, rewards), now);
            if (identity is not null) book.Add(new HeroGrowthReceipt { RequestKey = identity, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    private RaidLobby Lobby(Account account, JsonObject progress, long now)
    {
        var stages = StageStates(account, progress);
        var day = Today(progress, now);
        var masters = content.Stages.Values.Select(stage => stage.Group).Distinct().Order().Select(group =>
        {
            var record = progress["masters"]?[Key(group)];
            var masterPoints = (long?)record?["points"] ?? 0;
            return new RaidMaster(group, content.MasterLevel(group, masterPoints), masterPoints, (int?)record?["best"]);
        }).ToArray();
        var points = (long?)progress["points"] ?? 0;
        return new RaidLobby(stages, masters, points, content.RaidLevel(points), (int?)day["count"] ?? 0, content.DailyRewardLimit,
            ReadIds(day["used"]), ReadIds(day["legendUsed"]),
            DailyBosses(stages, day, now), (int?)day["rerolls"] ?? 0, (int?)progress["bonusCount"] ?? 0,
            stages.Where(stage => stage.Cleared).Select(stage => stage.Stage.Difficulty).DefaultIfEmpty().Max());
    }

    private RaidStageState[] StageStates(Account account, JsonObject progress)
    {
        var clears = StoryClearProgress.Project(account);
        var missions = progress["missions"] as JsonObject;
        var beginner = CurrentBeginner(progress);
        return content.Stages.Values.Where(stage => stage.Type != 3).Select(stage =>
        {
            var cleared = StoryClearProgress.HasCleared(clears, stage.StageId);
            var mission = stage.Unlock != RaidUnlock.Mission || content.Missions[stage.Requirement]
                .All(item => (bool?)missions?[Key(item.Id)]?["claimed"] == true);
            var prerequisite = stage.Unlock switch
            {
                RaidUnlock.PreviousRaid => StoryClearProgress.HasCleared(clears, content.Stages[stage.Requirement].StageId),
                RaidUnlock.Stage => StoryClearProgress.HasCleared(clears,
                    content.Stages.GetValueOrDefault(stage.Requirement)?.StageId ?? stage.Requirement),
                _ => true,
            };
            var open = stage.Type != 0 || stage.RaidId == beginner;
            return new RaidStageState(stage, open && (cleared || mission && prerequisite), cleared, mission, prerequisite,
                content.AbilityGroups.GetValueOrDefault(stage.RaidId), open);
        }).ToArray();
    }

    private bool IsRewarded(JsonObject day, bool challenge) =>
        !challenge && ((int?)day["count"] ?? 0) < content.DailyRewardLimit;

    private int CurrentBeginner(JsonObject progress)
    {
        var saved = (int?)progress["beginnerNext"];
        return saved is { } raid && beginnerOrder.Contains(raid) ? raid : beginnerOrder.FirstOrDefault();
    }

    private void AdvanceBeginner(JsonObject progress, WorldBossStage stage)
    {
        if (stage.Type != 0 || stage.RaidId != CurrentBeginner(progress)) return;
        var index = Array.IndexOf(beginnerOrder, stage.RaidId);
        progress["beginnerNext"] = beginnerOrder[(index + 1) % beginnerOrder.Length];
    }

    private long[] OwnedTeam(Account account, IReadOnlyList<int> groups)
    {
        var owned = account.Characters.Select(row => higher.Heroes.GetValueOrDefault(row.CharacterId))
            .OfType<HigherHero>().ToLookup(hero => hero.Group);
        return groups.Where(group => group > 0).Distinct().Select(group => owned[group].FirstOrDefault())
            .OfType<HigherHero>().Select(hero => (long)hero.Id).ToArray();
    }

    private RaidScore CalculateScore(WorldBossStage stage, int? remainingTime, long[]? team)
    {
        var growth = team?.Select(id => higher.Heroes.GetValueOrDefault(id)).OfType<HigherHero>()
            .Sum(hero => DispatchService.EstimateScore(hero.Tier, hero.Grade));
        var conquest = stage.Type != 3 && remainingTime is >= 0
            ? (int?)Math.Min(int.MaxValue, (stage.Difficulty + 4L) * 100_000L + remainingTime.Value) : null;
        return new(growth, conquest);
    }

    private RaidMissionState[] RecordMissions(JsonObject progress, WorldBossStage stage, int? time, int? health,
        IReadOnlySet<int> heroes)
    {
        var changes = new List<RaidMissionState>();
        foreach (var rule in content.Missions.SelectMany(group => group))
        {
            // Each condition is corroborated by the current ACHIEVE_DESC row, using the raid ID for 87-89
            // and the underlying stage ID for the older timed-clear condition.
            var matches = rule.Condition switch
            {
                46 => true,
                79 => rule.Value == stage.StageId && time is { } seconds && seconds <= rule.Argument,
                81 => health is { } percent && percent >= rule.Value,
                87 => rule.Value == stage.RaidId,
                88 => rule.Value == stage.RaidId && time is { } seconds && seconds <= rule.Argument,
                89 => rule.Value == stage.RaidId && heroes.Contains(rule.Argument),
                123 => rule.Value == stage.Group && rule.Argument == stage.Type,
                164 => rule.Value == stage.Group && stage.Type is 1 or 2,
                _ => false,
            };
            if (!matches) continue;
            var row = Object(Object(progress, "missions"), Key(rule.Id));
            var previous = (int?)row["count"] ?? 0;
            if ((bool?)row["claimed"] == true || previous >= rule.Target) continue;
            var count = checked(previous + 1);
            row["count"] = count;
            changes.Add(new(rule.Id, count, count >= rule.Target ? 1 : 0));
        }
        return changes.ToArray();
    }

    private static Dictionary<int, JsonObject> HeroState(Account account) => account.Characters
        .Select(hero => JsonNode.Parse(hero.DetailsJson)!.AsObject()).ToDictionary(hero => (int)hero["gid"]!);

    private static RaidMissionState ReadMission(JsonObject progress, IReadOnlyDictionary<int, JsonObject> heroes,
        WorldBossMission rule)
    {
        var stored = progress["missions"]?[Key(rule.Id)];
        if ((bool?)stored?["claimed"] == true) return new(rule.Id, rule.Target, 2);
        var count = (int?)stored?["count"] ?? 0;
        if (heroes.TryGetValue(rule.Value, out var hero) && rule.Condition is 29 or 30 &&
            (int?)hero[rule.Condition == 29 ? "grade" : "aLv"] >= rule.Argument) count = rule.Target;
        return new(rule.Id, count, count >= rule.Target ? 1 : 0);
    }

    private static JsonObject Read(Account account) => AccountProgressFragments.Read(account, Progress)?.AsObject() ?? new();

    private static JsonObject Today(JsonObject progress, long now)
    {
        var reset = ShopService.ResetDay(now);
        return progress["day"] is JsonObject day && (long?)day["reset"] == reset ? day : new JsonObject { ["reset"] = reset };
    }

    private static int[] ReadIds(JsonNode? rows) => rows?.Deserialize<int[]>() ?? [];

    private static JsonObject Object(JsonObject root, string key)
    {
        if (root[key] is JsonObject value) return value;
        var next = new JsonObject();
        root[key] = next;
        return next;
    }

    private static string Key(int value) => value.ToString(CultureInfo.InvariantCulture);
}
