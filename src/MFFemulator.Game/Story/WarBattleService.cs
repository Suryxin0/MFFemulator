using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record WarBattleStart(int Stage, bool SpendEnergy, string? RequestIdentity);
public sealed record WarBattleFinish(int Stage, string GameKey, bool Cleared, int Rank, int ClearTime,
    int SurvivedHeroes, int RemainingHealthPercent);
public sealed record WarBattleStarted(int Stage, int GameKey, bool EpicProgressChanged);
public sealed record WarSweep(InventoryAmount Ticket, long TicketCost, IReadOnlyList<WarBattleFinished> Clears,
    bool Dimension, bool EpicProgressChanged, InventoryAmount? HiddenTicket = null);
public sealed record WarBattleFinished(int Stage, bool Cleared, IReadOnlyList<WarReward> Rewards,
    IReadOnlyList<AccountItem> Items, int Contribution = 0, EpisodeCompletion? Episode = null,
    JsonArray? DispatchObjectives = null, bool EpicProgressChanged = false, WarReward? DimensionTarget = null,
    EpicPartDrop? CollectionPart = null, DispatchExperience? DispatchExperience = null, WarReward? HiddenReward = null);

public sealed class WarBattleService(IStoryAccountStore accounts, IHeroGrowthAccountStore receiptsStore,
    WarContent content, RewardInventory inventory, WarMissionService missions, DynamicStoryService dynamicStory,
    DispatchService dispatch, EpicQuestService epic, Func<int, int>? random = null)
{
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    public bool IsDimensionStage(int stage) => content.DimensionStages.ContainsKey(stage);

    public bool SupportsSweep(int stage) => content.Stages.TryGetValue(stage, out var definition) &&
        definition.ClearTickets > 0 && (IsDimensionStage(stage) || definition.IsEpicQuest);

    public Task<JsonObject?> StartAsync(AccountSession session, WarBattleStart request,
        Func<Account, WarBattleStarted, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, token) =>
        {
            if (!content.Stages.TryGetValue(request.Stage, out var stage)) return null;
            var identity = request.RequestIdentity is { } key ? "war:" + key : null;
            if (identity is not null && await runs.FindStartAsync(identity, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!["start"]!.AsObject();

            var clearInfo = StoryClearProgress.Project(account);
            var episode = dynamicStory.BattleEpisode(stage.Id);
            if (episode is { Type: 2 } && !dynamicStory.Unlocked(account, episode)) return null;
            if (stage.FirstPrerequisite != 0 && !StoryClearProgress.HasCleared(clearInfo, stage.FirstPrerequisite) ||
                stage.SecondPrerequisite != 0 && !StoryClearProgress.HasCleared(clearInfo, stage.SecondPrerequisite))
                return null;
            var cost = request.SpendEnergy ? stage.EnergyCost : 0;
            SpendEnergy(account, cost, now);
            int gameKey;
            do { gameKey = RandomNumberGenerator.GetInt32(1, int.MaxValue); }
            while (await runs.FindAsync(gameKey.ToString(), token) is not null);
            var response = respond(account, new(stage.Id, gameKey, epic.RecordEnergySpend(account, cost)), now);
            var state = new JsonObject { ["war"] = true, ["start"] = response.DeepClone(), ["spentEnergy"] = cost > 0,
                ["episode"] = episode is { Type: 2 } ? episode.Id : dynamicStory.ActiveBattle(account, stage.Id) };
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
            if (state["finish"] is { } previous) return previous.DeepClone().AsObject();

            var rewards = new List<WarReward>();
            var changed = new Dictionary<long, AccountItem>();
            var contribution = 0;
            EpisodeCompletion? episodeResult = null;
            JsonArray? dispatchObjectives = null;
            var epicProgressChanged = false;
            WarReward? dimensionTarget = null;
            EpicPartDrop? collectionPart = null;
            DispatchExperience? dispatchExperience = null;
            if (request.Cleared)
            {
                var clearInfo = StoryClearProgress.Project(account);
                var first = !StoryClearProgress.HasCleared(clearInfo, stage.Id);
                StoryClearProgress.RecordClear(account, clearInfo, stage.Id, request.Rank);
                if (first)
                    rewards.AddRange(content.FirstClearRewards[stage.Id].Where(x => inventory.CanGrantFixed(x.Type, x.Value)));
                if ((bool?)state["spentEnergy"] == true && content.DimensionStages.GetValueOrDefault(stage.Id) is { } dimension)
                {
                    rewards.AddRange(DimensionDrops(stage.Id));
                    dimensionTarget = missions.RollDimensionTarget(account, dimension, now, draw);
                    if (dimensionTarget is not null)
                        foreach (var item in missions.Grant(account, dimensionTarget)) changed[item.InstanceId] = item;
                    contribution = ClearScore(stage.Id, request.Rank);
                    missions.AddDimensionScore(account, contribution, now);
                }
                foreach (var reward in rewards)
                    foreach (var item in missions.Grant(account, reward))
                        changed[item.InstanceId] = item;
                if ((int?)state["episode"] is { } episode)
                    episodeResult = dynamicStory.CompleteBattle(account, episode, stage.Id, now);
                dispatchObjectives = dispatch.RecordClear(account, request, state);
                dispatchExperience = dispatch.AwardExperience(account, stage, request.Rank);
                epicProgressChanged = epic.RecordClear(account, stage.Id, stage.Type, stage.Chapter);
                collectionPart = epic.RollCollectionPart(account, stage, draw);
            }
            var response = respond(account, new(stage.Id, request.Cleared, rewards,
                changed.Values.ToArray(),
                contribution, episodeResult, dispatchObjectives, epicProgressChanged, dimensionTarget,
                collectionPart, dispatchExperience), now);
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
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            if (count <= 0 || !SupportsSweep(stageId)) return null;
            var stage = content.Stages[stageId];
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
                if (dimension is null || content.DimensionRewards[dimension.RewardGroup]
                        .SingleOrDefault(reward => reward.Kind == 2) is not { } rule ||
                    !content.DimensionHiddenDraws.TryGetValue(rule.RandomPool, out hiddenPool))
                    return null;
                hiddenTicket = account.Items.SingleOrDefault(item => item.InstanceId == hiddenSerial &&
                    item.ItemId == content.DimensionHiddenTicket);
                if (hiddenTicket is null || hiddenTicket.Quantity < count) return null;
            }
            var required = (long)stage.ClearTickets * count;
            var energy = (long)stage.EnergyCost * count;
            if (ticket is null || ticket.Quantity < required ||
                account.Balances.Single(balance => balance.Resource == "ge").Amount < energy) return null;
            SpendEnergy(account, energy, now);
            var energyProgressChanged = epic.RecordEnergySpend(account, energy);
            var consumed = InventoryChanges.Consume(account, ticket, required);
            var hiddenConsumed = hiddenTicket is null ? null : InventoryChanges.Consume(account, hiddenTicket, count);
            var results = new List<WarBattleFinished>(count);
            var contribution = dimension is null ? 0 : ClearScore(stageId, 3);
            for (var index = 0; index < count; index++)
            {
                var rewards = dimension is null ? [] : DimensionDrops(stageId);
                var hero = dimension is null ? null : missions.RollDimensionTarget(account, dimension, now, draw);
                var hidden = hiddenPool is null ? null : RollHidden(hiddenPool);
                IEnumerable<WarReward> grants = hero is null ? rewards : rewards.Append(hero);
                if (hidden is not null) grants = grants.Append(hidden);
                var items = grants.SelectMany(reward => missions.Grant(account, reward)).DistinctBy(item => item.InstanceId).ToArray();
                var part = epic.RollCollectionPart(account, stage, draw);
                results.Add(new(stageId, true, rewards, items, contribution, DimensionTarget: hero,
                    CollectionPart: part, HiddenReward: hidden));
            }
            StoryClearProgress.RecordClear(account, clears, stageId, 0, count);
            missions.AddDimensionScore(account, checked(contribution * count), now);
            var epicProgressChanged = epic.RecordClear(account, stageId, stage.Type, stage.Chapter, count);
            var response = respond(account, new(consumed, required, results, dimension is not null,
                epicProgressChanged || energyProgressChanged, hiddenConsumed), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    private WarReward RollHidden(ShopReward[] pool)
    {
        var roll = draw(1_000_000);
        var pick = pool.First(reward => (roll -= reward.Weight) < 0);
        return new(pick.Type, pick.Value, pick.Quantity);
    }

    private WarReward[] DimensionDrops(int stage) => content.DimensionRewards[content.DimensionStages[stage].RewardGroup]
        .Where(reward => reward.Kind == 1 && reward.Type == 6)
        .Select(reward => new WarReward(reward.Type, reward.Value,
            RandomNumberGenerator.GetInt32(reward.Minimum, reward.Maximum + 1))).ToArray();

    private int ClearScore(int stage, int rank) =>
        content.Scores.GetValueOrDefault(checked(stage * 10 + Math.Clamp(rank, 1, 3)))?.Points ?? 0;

    private static void SpendEnergy(Account account, long cost, long now)
    {
        if (cost <= 0) return;
        CurrencyChanges.Spend(account, "ge", cost);
        var metadata = AccountProgressFragments.Read(account, "ugi")!.AsObject();
        metadata["geCTime"] = now;
        AccountProgressFragments.Save(account, "ugi", metadata);
    }
}
