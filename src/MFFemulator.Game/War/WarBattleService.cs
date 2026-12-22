using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record WarBattleStart(int Stage, bool SpendEnergy, string? RequestIdentity, long HiddenSerial = 0);
public sealed record WarBattleFinish(int Stage, string GameKey, bool Cleared, int Rank, int ClearTime,
    int SurvivedHeroes, int RemainingHealthPercent);
public sealed record WarBattleStarted(int Stage, int GameKey, bool EpicProgressChanged, InventoryAmount? HiddenTicket = null);
public sealed record WarSweep(InventoryAmount Ticket, long TicketCost, IReadOnlyList<WarBattleFinished> Clears,
    bool Dimension, bool EpicProgressChanged, InventoryAmount? HiddenTicket = null, bool Legend = false,
    int? TodayPlays = null, ShieldBattleExperience? Shield = null, int FuturePassPoints = 0);
public sealed record WarBattleFinished(int Stage, bool Cleared, IReadOnlyList<WarReward> Rewards,
    IReadOnlyList<AccountItem> Items, int Contribution = 0, EpisodeCompletion? Episode = null,
    JsonArray? DispatchObjectives = null, bool EpicProgressChanged = false, WarReward? DimensionTarget = null,
    EpicPartDrop? CollectionPart = null, DispatchExperience? DispatchExperience = null, WarReward? HiddenReward = null,
    LegendBattleLoot? LegendLoot = null, IReadOnlyList<int>? EpicSearchGroups = null,
    InventoryAmount? HiddenTicket = null, int? TodayPlays = null,
    ShieldBattleExperience? Shield = null, StageCollectionDrop? Archive = null, int FuturePassPoints = 0);

public sealed class WarBattleService(IStoryAccountStore accounts, IAccountReceiptStore receiptsStore,
    WarContent content, RewardInventory inventory, WarMissionService missions, DynamicStoryService dynamicStory,
    DispatchService dispatch, EpicQuestService epic, Func<int, int>? random = null,
    ShieldProgression? shield = null, StageCollectionService? archives = null, FuturePassService? futurePass = null)
{
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private const string EpicPlayWindow = "epicStagePlayWindow";
    public int HiddenTicketItem => content.DimensionHiddenTicket;
    public bool IsDimensionStage(int stage) => content.DimensionStages.ContainsKey(stage);

    public bool SupportsSweep(int stage) => content.Stages.TryGetValue(stage, out var definition) &&
        definition.ClearTickets > 0 && (IsDimensionStage(stage) || definition.IsEpicQuest ||
            dynamicStory.SupportsChallengeSweep(definition));

    public Task<JsonObject?> StartAsync(AccountSession session, WarBattleStart request,
        Func<Account, WarBattleStarted, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, token) =>
        {
            if (!content.Stages.TryGetValue(request.Stage, out var stage) || stage.Type == 61) return null;
            var identity = request.RequestIdentity is { } key ? "war:" + key : null;
            if (identity is not null && await runs.FindStartAsync(identity, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!["start"]!.AsObject();

            var clearInfo = StoryClearProgress.Project(account);
            var episode = dynamicStory.BattleEpisode(stage.Id);
            if (episode is { Type: 2 } && !dynamicStory.Unlocked(account, episode)) return null;
            if (stage.FirstPrerequisite != 0 && !StoryClearProgress.HasCleared(clearInfo, stage.FirstPrerequisite) ||
                stage.SecondPrerequisite != 0 && !StoryClearProgress.HasCleared(clearInfo, stage.SecondPrerequisite))
                return null;
            if (TodayPlays(account, stage, now) is { } used && used >= stage.DailyPlayLimit) return null;
            var price = request.SpendEnergy ? content.Burning.Cost(account, stage, 1, now) : default;
            var cost = price.Energy;
            var hiddenPool = request.HiddenSerial > 0 ? HiddenPool(stage.Id) : null;
            var hiddenTicket = hiddenPool is null ? null : FindHiddenTicket(account, request.HiddenSerial);
            if (request.HiddenSerial > 0 && (hiddenTicket is null || hiddenTicket.Quantity < 1 || cost <= 0 ||
                    account.Balances.Single(balance => balance.Resource == "ge").Amount < cost)) return null;
            price.Spend(account);
            var hiddenConsumed = hiddenTicket is null ? null : InventoryChanges.Consume(account, hiddenTicket, 1);
            int gameKey;
            do { gameKey = RandomNumberGenerator.GetInt32(1, int.MaxValue); }
            while (await runs.FindAsync(gameKey.ToString(), token) is not null);
            var response = respond(account, new(stage.Id, gameKey, epic.RecordEnergySpend(account, cost), hiddenConsumed), now);
            var state = new JsonObject { ["war"] = true, ["start"] = response.DeepClone(), ["spentEnergy"] = cost > 0,
                ["spentEnergyAmount"] = cost,
                ["episode"] = episode is { Type: 2 } ? episode.Id : dynamicStory.ActiveBattle(account, stage.Id) };
            if (hiddenConsumed is not null) state["usedHiddenTicket"] = true;
            if (content.DispatchObjectives.Contains(stage.Id))
            {
                var team = DispatchService.BattleTeam(account);
                state["dispatchTeam"] = new JsonArray(team.Select(hero =>
                    JsonNode.Parse(hero.DetailsJson)!["gid"]!.DeepClone()).ToArray());
                state["dispatchForms"] = new JsonArray(team.Select(hero =>
                    (JsonNode?)JsonValue.Create(hero.CharacterId)).ToArray());
            }
            runs.Add(new StoryRun { GameKey = gameKey.ToString(), StageId = stage.Id, ValueJson = state.ToJsonString() }, identity);
            return response;
        }, cancellationToken);

    public Task<JsonObject?> FinishAsync(AccountSession session, WarBattleFinish request,
        Func<Account, WarBattleFinished, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, token) =>
        {
            if (!content.Stages.TryGetValue(request.Stage, out var stage) ||
                await runs.FindAsync(request.GameKey, token) is not { } run || run.StageId != stage.Id) return null;
            var state = JsonNode.Parse(run.ValueJson)!.AsObject();
            if ((bool?)state["war"] != true) return null;
            if (state["finish"] is JsonObject previous) return FuturePassService.ReplaySettlement(previous);

            var rewards = new List<WarReward>();
            var changed = new Dictionary<long, AccountItem>();
            var contribution = 0;
            EpisodeCompletion? episodeResult = null;
            JsonArray? dispatchObjectives = null;
            var epicProgressChanged = false;
            WarReward? dimensionTarget = null;
            EpicPartDrop? collectionPart = null;
            DispatchExperience? dispatchExperience = null;
            WarReward? hiddenReward = null;
            LegendBattleLoot? legendLoot = null;
            IReadOnlyList<int> epicSearchGroups = [];
            ShieldBattleExperience? shieldExperience = null;
            StageCollectionDrop? archive = null;
            var passPoints = 0;
            var today = TodayPlays(account, stage, now);
            if (request.Cleared && (today is null || today < stage.DailyPlayLimit))
            {
                if (today is not null) today = AddTodayPlays(account, stage, now, 1);
                var clearInfo = StoryClearProgress.Project(account);
                var first = !StoryClearProgress.HasCleared(clearInfo, stage.Id);
                StoryClearProgress.RecordClear(account, clearInfo, stage.Id, request.Rank);
                AchievementEvent.Record(account, AchievementActivity.ClearStage, stage.Id);
                AchievementEvent.Record(account, AchievementActivity.ClearStageType, stage.Type);
                if (first)
                    rewards.AddRange(content.FirstClearRewards[stage.Id].Where(x => inventory.CanGrantFixed(x.Type, x.Value)));
                if ((bool?)state["spentEnergy"] == true && content.DimensionStages.GetValueOrDefault(stage.Id) is { } dimension)
                {
                    DailyAchievementEvents.Record(account, DailyAchievementActivity.DimensionCleared);
                    rewards.AddRange(DimensionDrops(stage.Id, dimension.Difficulty));
                    if ((bool?)state["usedHiddenTicket"] == true && HiddenPool(stage.Id) is { } pool)
                    {
                        hiddenReward = RollHidden(pool);
                        foreach (var item in missions.Grant(account, hiddenReward)) changed[item.InstanceId] = item;
                    }
                    dimensionTarget = missions.RollDimensionTarget(account, dimension, now, draw);
                    if (dimensionTarget is not null)
                        foreach (var item in missions.Grant(account, dimensionTarget)) changed[item.InstanceId] = item;
                    contribution = ClearScore(stage.Id, request.Rank);
                    missions.AddDimensionScore(account, contribution, now);
                }
                if ((bool?)state["spentEnergy"] == true && stage.IsEpicQuest)
                    rewards.AddRange(EpicDrops(account, stage, now));
                foreach (var reward in rewards)
                    foreach (var item in missions.Grant(account, reward))
                        changed[item.InstanceId] = item;
                if ((int?)state["episode"] is { } episode)
                {
                    var paidEnergy = (bool?)state["spentEnergy"] == true;
                    episodeResult = dynamicStory.CompleteBattle(account, episode, stage.Id, now, paidEnergy);
                    if (paidEnergy) legendLoot = dynamicStory.AwardChallengeLoot(account, stage, now, draw);
                }
                dispatchObjectives = dispatch.RecordClear(account, request, state);
                dispatchExperience = dispatch.AwardExperience(account, stage, request.Rank, now);
                epicProgressChanged = epic.RecordClear(account, stage.Id, stage.Type, stage.Chapter);
                if ((bool?)state["spentEnergy"] == true)
                {
                    epicSearchGroups = epic.RecordSearch(account, stage.Type, draw);
                    archive = archives?.RollWarClear(account, stage.Id, stage.Type, now);
                    passPoints = futurePass?.RecordStage(account, stage.Type, now) ?? 0;
                }
                if ((long?)state["spentEnergyAmount"] is long spent)
                    shieldExperience = shield?.AwardBattle(account, spent, now);
                epicProgressChanged |= epicSearchGroups.Count > 0;
                collectionPart = epic.RollCollectionPart(account, stage, draw);
            }
            InventoryAmount? hiddenBalance = null;
            if ((long?)state["start"]?["desc"]?["hiddenTicketISN"] is > 0 and var serial)
                hiddenBalance = new(serial, FindHiddenTicket(account, serial)?.Quantity ?? 0);
            var response = respond(account, new(stage.Id, request.Cleared, rewards,
                changed.Values.ToArray(),
                contribution, episodeResult, dispatchObjectives, epicProgressChanged, dimensionTarget,
                collectionPart, dispatchExperience, hiddenReward, legendLoot, epicSearchGroups, hiddenBalance, today,
                shieldExperience, archive, passPoints), now);
            state["finish"] = response.DeepClone();
            run.ValueJson = state.ToJsonString();
            return response;
        }, cancellationToken);

    public Task<JsonObject?> SweepAsync(AccountSession session, int stageId, long serial, int count, long hiddenSerial,
        string? fingerprint, Func<Account, WarSweep, long, JsonObject> respond, CancellationToken cancellationToken) =>
        receiptsStore.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var dimension = content.DimensionStages.GetValueOrDefault(stageId);
            var key = fingerprint is null ? null :
                (dimension is null ? "epic:sweep:" : "dimension:sweep:") + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } saved)
                return FuturePassService.ReplaySettlement(JsonNode.Parse(saved.ValueJson)!.AsObject());
            if (count <= 0 || !SupportsSweep(stageId)) return null;
            var stage = content.Stages[stageId];
            var today = TodayPlays(account, stage, now);
            if (today is { } used && count > stage.DailyPlayLimit - used) return null;
            var legend = dynamicStory.SupportsChallengeSweep(stage) ? dynamicStory.BattleEpisode(stageId) : null;
            var clears = StoryClearProgress.Project(account);
            // The client uses the best rank among all daily maps at this
            // difficulty for Dimension, and the individual clear for Epic Quest.
            if (!clears["stageClearInfo"]!.AsArray().OfType<JsonObject>().Any(row =>
                    (int?)row["cc"] > 0 && (int?)row["br"] >= 3 &&
                    (dimension is null ? (int?)row["id"] == stageId :
                        content.DimensionStages.GetValueOrDefault((int)row["id"]!)?.Difficulty == dimension.Difficulty)))
                return null;
            var ticket = account.Items.SingleOrDefault(item => item.InstanceId == serial && item.ItemType == 301);
            AccountItem? hiddenTicket = null;
            ShopReward[]? hiddenPool = null;
            if (hiddenSerial > 0)
            {
                hiddenPool = HiddenPool(stageId);
                if (hiddenPool is null) return null;
                hiddenTicket = FindHiddenTicket(account, hiddenSerial);
                if (hiddenTicket is null || hiddenTicket.Quantity < count) return null;
            }
            var required = (long)stage.ClearTickets * count;
            var price = content.Burning.Cost(account, stage, count, now);
            var energy = price.Energy;
            if (ticket is null || ticket.Quantity < required ||
                account.Balances.Single(balance => balance.Resource == "ge").Amount < energy) return null;
            price.Spend(account);
            var energyProgressChanged = epic.RecordEnergySpend(account, energy);
            var consumed = InventoryChanges.Consume(account, ticket, required);
            var hiddenConsumed = hiddenTicket is null ? null : InventoryChanges.Consume(account, hiddenTicket, count);
            var results = new List<WarBattleFinished>(count);
            var contribution = dimension is null ? 0 : ClearScore(stageId, 3);
            var searchChanged = false;
            for (var index = 0; index < count; index++)
            {
                var rewards = dimension is not null ? DimensionDrops(stageId, dimension.Difficulty) :
                    stage.IsEpicQuest ? EpicDrops(account, stage, now) : [];
                var hero = dimension is null ? null : missions.RollDimensionTarget(account, dimension, now, draw);
                var hidden = hiddenPool is null ? null : RollHidden(hiddenPool);
                IEnumerable<WarReward> grants = hero is null ? rewards : rewards.Append(hero);
                if (hidden is not null) grants = grants.Append(hidden);
                var items = grants.SelectMany(reward => missions.Grant(account, reward)).DistinctBy(item => item.InstanceId).ToArray();
                var part = epic.RollCollectionPart(account, stage, draw);
                var search = epic.RecordSearch(account, stage.Type, draw);
                searchChanged |= search.Count > 0;
                var episode = legend is null ? null : dynamicStory.CompleteBattle(account, legend.Id, stage.Id, now);
                var loot = legend is null ? null : dynamicStory.AwardChallengeLoot(account, stage, now, draw);
                results.Add(new(stageId, true, rewards, items, contribution, episode, DimensionTarget: hero,
                    CollectionPart: part, HiddenReward: hidden, LegendLoot: loot, EpicSearchGroups: search,
                    Archive: energy > 0 ? archives?.RollWarClear(account, stage.Id, stage.Type, now) : null));
            }
            StoryClearProgress.RecordClear(account, clears, stageId, 0, count);
            AchievementEvent.Record(account, AchievementActivity.ClearStage, stageId, amount: count);
            AchievementEvent.Record(account, AchievementActivity.ClearStageType, stage.Type, amount: count);
            missions.AddDimensionScore(account, checked(contribution * count), now);
            if (dimension is not null) DailyAchievementEvents.Record(account, DailyAchievementActivity.DimensionCleared, count);
            var epicProgressChanged = epic.RecordClear(account, stageId, stage.Type, stage.Chapter, count);
            if (today is not null) today = AddTodayPlays(account, stage, now, count);
            var shieldExperience = shield?.AwardBattle(account, energy, now);
            var passPoints = futurePass?.RecordStage(account, stage.Type, now, count) ?? 0;
            var response = respond(account, new(consumed, required, results, dimension is not null,
                epicProgressChanged || energyProgressChanged || searchChanged, hiddenConsumed, legend is not null, today,
                shieldExperience, passPoints), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    public void ProjectTodayPlays(Account account, JsonObject stageInfo, long now)
    {
        var counts = ReadTodayPlays(account, now);
        if (counts.Count == 0) return;
        var rows = stageInfo["todayStagePlayCountList"] as JsonArray;
        if (rows is null) stageInfo["todayStagePlayCountList"] = rows = new JsonArray();
        foreach (var (key, plays) in counts)
        {
            var stage = int.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
            var row = rows.OfType<JsonObject>().SingleOrDefault(row => (int?)(row["id"] ?? row["stageID"]) == stage);
            if (row is null) rows.Add(row = new JsonObject { ["id"] = stage });
            row["pc"] = plays!.DeepClone();
        }
    }

    private static int? TodayPlays(Account account, WarStage stage, long now) =>
        stage.IsEpicQuest && stage.DailyPlayLimit > 0 ? (int?)ReadTodayPlays(account, now)[StageKey(stage)] ?? 0 : null;

    private static JsonObject ReadTodayPlays(Account account, long now)
    {
        var saved = AccountProgressFragments.Read(account, EpicPlayWindow);
        return (long?)saved?["end"] == ShopService.ResetDay(now) && saved?["counts"] is JsonObject counts
            ? counts.DeepClone().AsObject() : new JsonObject();
    }

    private static int AddTodayPlays(Account account, WarStage stage, long now, int amount)
    {
        var counts = ReadTodayPlays(account, now);
        var key = StageKey(stage);
        var used = ((int?)counts[key] ?? 0) + amount;
        counts[key] = used;
        AccountProgressFragments.Save(account, EpicPlayWindow,
            new JsonObject { ["end"] = ShopService.ResetDay(now), ["counts"] = counts });
        return used;
    }

    private static string StageKey(WarStage stage) => stage.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private ShopReward[]? HiddenPool(int stage) =>
        content.DimensionStages.GetValueOrDefault(stage) is { } dimension &&
        content.DimensionRewards[dimension.RewardGroup].SingleOrDefault(row => row.Kind == 2) is { } rule
            ? content.DimensionHiddenDraws.GetValueOrDefault(rule.RandomPool) : null;

    private AccountItem? FindHiddenTicket(Account account, long serial) =>
        account.Items.SingleOrDefault(item => item.InstanceId == serial && item.ItemId == content.DimensionHiddenTicket);

    private WarReward RollHidden(ShopReward[] pool)
    {
        var roll = draw(1_000_000);
        var pick = pool.First(reward => (roll -= reward.Weight) < 0);
        return new(pick.Type, pick.Value, pick.Quantity);
    }

    private WarReward[] DimensionDrops(int stage, int difficulty)
    {
        var rewards = content.DimensionRewards[content.DimensionStages[stage].RewardGroup]
            .Where(reward => reward.Kind == 1 && reward.Type == 6)
            .Select(reward => new WarReward(reward.Type, reward.Value,
                reward.Minimum + draw(reward.Maximum - reward.Minimum + 1))).ToList();
        var candidates = content.StageDrops[stage].Where(row => row.Kind == 3 && row.Item != 365 &&
                inventory.CanGrantFixed(100, row.Item)).Select(row => row.Item).Distinct().ToHashSet();
        int Scale(int quantity) => Math.Max(1, quantity * difficulty / 15);
        rewards.Add(new(3, 0, Scale(9004)));
        foreach (var (item, minimum, span) in new[] { (10199001, 2, 9), (10199002, 7, 22), (3005, 1, 3) })
            if (candidates.Remove(item))
                rewards.Add(new(100, item, Scale(minimum + draw(span))));

        var equipment = candidates.Where(inventory.IsEquipment).Order().ToArray();
        if (equipment.Length > 0)
        {
            var item = equipment[draw(equipment.Length)];
            candidates.Remove(item);
            rewards.Add(new(100, item, 1));
        }
        if (candidates.Count > 0 && draw(100) < content.DimensionExtraDropPercent)
        {
            var groups = candidates.Order().GroupBy(inventory.ItemType).OrderBy(group => group.Key)
                .Select(group => group.ToArray()).ToArray();
            var group = groups[draw(groups.Length)];
            rewards.Add(new(100, group[draw(group.Length)], 1));
        }
        return rewards.ToArray();
    }

    private WarReward[] EpicDrops(Account account, WarStage stage, long now)
    {
        var candidates = content.StageDrops[stage.Id].Where(row => inventory.CanGrantFixed(100, row.Item)).Distinct().ToArray();
        var materials = candidates.Where(row => row.Kind == 3 && !inventory.IsEquipment(row.Item));
        var rewards = materials.Select(row => new WarReward(100, row.Item, 1 + draw(3))).ToList();
        var fragments = candidates.Where(row => row.Kind == 4).ToArray();
        if (fragments.Length == 0) return rewards.ToArray();
        const string window = "epicFragmentWindow";
        var end = ShopService.ResetDay(now);
        var state = AccountProgressFragments.Read(account, window)?.AsObject();
        if ((long?)state?["end"] != end) state = new JsonObject { ["end"] = end, ["counts"] = new JsonObject() };
        var counts = state!["counts"]!.AsObject();
        var key = stage.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var count = (int?)counts[key] ?? 0;
        if (stage.DailyFragmentLimit > 0 && count < stage.DailyFragmentLimit)
        {
            rewards.AddRange(fragments.Select(row => new WarReward(100, row.Item, 1 + draw(3))));
            counts[key] = count + 1;
            AccountProgressFragments.Save(account, window, state);
        }
        return rewards.ToArray();
    }

    private int ClearScore(int stage, int rank) =>
        content.Scores.GetValueOrDefault(checked(stage * 10 + Math.Clamp(rank, 1, 3)))?.Points ?? 0;
}
