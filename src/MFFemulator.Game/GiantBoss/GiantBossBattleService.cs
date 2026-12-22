using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.GiantBoss;

public sealed record GiantBossStarted(string GameKey, GiantBossStage Stage, int ExtraRewards, int EnergySpent,
    int BurningPointsSpent, int[] ReadyHeroes, int[] EligibleBonusHeroes);
public sealed record GiantBossRewardCycle(int Number, IReadOnlyList<WarReward> Rewards);
public sealed record GiantBossFinished(string GameKey, GiantBossOutcome Outcome, int[] DeployedHeroes, int RefundedBurningPoints,
    IReadOnlyList<GiantBossRewardCycle> Cycles, IReadOnlyList<AccountItem> Items, IReadOnlyDictionary<int, int> DailyRewardCounts,
    long FinishedAt, ShieldBattleExperience? ShieldExperience, StageCollectionDrop? Archive = null, int PassPoints = 0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsReplay { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? MatchId { get; init; }
}

public sealed class GiantBossBattleService(IStoryAccountStore battles, IGiantBossSoloRooms rooms,
    GiantBossContent content, HigherGrowthContent heroes, RewardInventory inventory, ShieldProgression shield, StageCollectionService collection, FuturePassService pass, Func<int, int>? draw = null)
{
    private const string RunField = "giantBossSolo";
    private const string RewardHistory = "giantBossRewards";
    private const int BonusChancePercent = 10;
    private readonly Func<int, int> next = draw ?? RandomNumberGenerator.GetInt32;

    public Task<GiantBossStarted?> StartAsync(AccountSession session, string matchId, CancellationToken cancellationToken = default) =>
        battles.ExecuteStoryAsync<GiantBossStarted>(session, async (account, runs, now, token) =>
        {
            var identity = $"{RunField}:{matchId}";
            if (await runs.FindStartAsync(identity, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!["start"]!.Deserialize<GiantBossStarted>();

            if (await rooms.ReadAdmissionAsync(session, matchId, token) is not { } room ||
                !content.Stages.TryGetValue(room.RaidId, out var stage) || stage.Participants != 1 ||
                room.ExtraRewards < 0 || room.ExtraRewards > content.MaximumExtraRewards)
                return null;

            var difficulty = content.Difficulties[stage.Difficulty];
            var points = checked(room.ExtraRewards * difficulty.RewardBoost);
            if (account.Balances.Single(row => row.Resource == "ge").Amount < stage.Energy ||
                account.Balances.Single(row => row.Resource == "gbp").Amount < points)
                return null;
            ValidateDelivery(content.Rewards[stage.RewardGroup]);

            string gameKey;
            do { gameKey = RandomNumberGenerator.GetInt32(1, int.MaxValue).ToString(CultureInfo.InvariantCulture); }
            while (await runs.FindAsync(gameKey, token) is not null);

            var ready = room.ReadyHeroes.Where(id => id > 0).Distinct().ToArray();
            var weekly = WeeklyBonusHeroes(stage.Difficulty, now).ToHashSet();
            var eligible = account.Characters.Where(hero => EligibleForBonus(hero, weekly, difficulty))
                .Select(hero => heroes.Heroes[hero.CharacterId].Group).Intersect(ready).Order().ToArray();
            var started = new GiantBossStarted(gameKey, stage, room.ExtraRewards, stage.Energy, points, ready, eligible);
            CurrencyChanges.Spend(account, "ge", stage.Energy);
            if (points != 0) CurrencyChanges.Spend(account, "gbp", points);
            var value = new JsonObject { [RunField] = matchId, ["start"] = JsonSerializer.SerializeToNode(started) };
            runs.Add(new StoryRun { GameKey = gameKey, StageId = stage.Stage, ValueJson = value.ToJsonString() }, identity);
            return started;
        }, cancellationToken);

    public Task<GiantBossFinished?> FinishAsync(AccountSession session, string gameKey, CancellationToken cancellationToken = default) =>
        battles.ExecuteStoryAsync<GiantBossFinished>(session, async (account, runs, now, token) =>
        {
            if (await runs.FindAsync(gameKey, token) is not { } run) return null;
            var stored = JsonNode.Parse(run.ValueJson)!.AsObject();
            if ((string?)stored[RunField] is not { } matchId) return null;
            if (stored["finish"] is { } previous) return previous.Deserialize<GiantBossFinished>()! with { IsReplay = true };

            if (await rooms.ReadResultAsync(session, matchId, token) is not { } result || !Enum.IsDefined(result.Outcome)) return null;
            var started = stored["start"]!.Deserialize<GiantBossStarted>()!;
            var deployed = result.DeployedHeroes.Intersect(started.ReadyHeroes).Order().ToArray();
            var cycles = new List<GiantBossRewardCycle>();
            var items = new Dictionary<long, AccountItem>();
            var history = AccountProgressFragments.Read(account, RewardHistory)?.AsObject() ?? new();
            var date = GiantBossContent.Date(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var counts = history[date]?.Deserialize<Dictionary<int, int>>() ?? new();
            var refund = 0;
            ShieldBattleExperience? shieldExperience = null;
            StageCollectionDrop? archive = null;
            var passPoints = 0;
            if (result.Outcome == GiantBossOutcome.Victory)
            {
                var rewards = content.Rewards[started.Stage.RewardGroup];
                var ordinary = rewards.Where(row => row.Label == 0).GroupBy(row => row.Order).OrderBy(group => group.Key).ToArray();
                var earnsBonus = deployed.Intersect(started.EligibleBonusHeroes).Any() && next(100) < BonusChancePercent;
                var bonus = earnsBonus ? rewards.Where(row => row.Label == 1).GroupBy(row => row.Order).OrderBy(group => group.Key).ToArray() : [];
                for (var cycle = 0; cycle <= started.ExtraRewards; cycle++)
                {
                    var positions = cycle == 0 ? ordinary.Concat(bonus) : ordinary;
                    cycles.Add(new(cycle, AwardCycle(account, positions, counts, items)));
                }
                history[date] = JsonSerializer.SerializeToNode(counts);
                AccountProgressFragments.Save(account, RewardHistory, history);
                shieldExperience = shield.AwardBattle(account, started.EnergySpent, now);
                DailyAchievementEvents.Record(account, DailyAchievementActivity.GiantBossCleared);
                AchievementEvent.Record(account, AchievementActivity.ClearStage, started.Stage.Stage);
                AchievementEvent.Record(account, AchievementActivity.ClearStageType, GiantBossContent.StageType);
                passPoints = pass.RecordStage(account, GiantBossContent.StageType, now);
                archive = collection.RollSinglePiece(account, content.ArchivePiece);
                GiantBossLobby.RecordVictory(account, now, deployed, counts);
            }
            else if (started.BurningPointsSpent > 0)
            {
                refund = started.BurningPointsSpent;
                CurrencyChanges.Add(account, "gbp", refund);
            }

            var finished = new GiantBossFinished(gameKey, result.Outcome, deployed, refund, cycles, items.Values.ToArray(),
                counts, now, shieldExperience, archive, passPoints);
            stored["finish"] = JsonSerializer.SerializeToNode(finished);
            run.ValueJson = stored.ToJsonString();
            return finished with { MatchId = matchId };
        }, cancellationToken);

    public int[] WeeklyBonusHeroes(int difficulty, long now)
    {
        var rule = content.Difficulties[difficulty];
        var bonus = content.BonusHeroes;
        // SetBonusHeroInfo resolves the exact synergy card, using uniform 0 for unowned heroes.
        // Base MaximumLevel does not include potential growth to the higher difficulty levels.
        var groups = heroes.Heroes.Values.Where(hero => hero.Visible && hero.Uniform == 0 &&
            hero.Tier == rule.SynergyTier && hero.Grade == rule.SynergyGrade)
            .Select(hero => hero.Group).Distinct().Order().ToArray();
        // Day zero is a Monday, and the game day uses the same offset as the lobby.
        var week = GiantBossContent.Date(now).DayNumber / 7;
        var count = Math.Min(bonus.Count, groups.Length);
        var offset = count == 0 ? 0 : (week + difficulty - 1) * count % groups.Length;
        return Enumerable.Range(0, count).Select(index => groups[(index + offset) % groups.Length]).ToArray();
    }

    private bool EligibleForBonus(AccountCharacter hero, IReadOnlySet<int> weekly, GiantBossDifficulty rule) =>
        heroes.Heroes.TryGetValue(hero.CharacterId, out var form) && weekly.Contains(form.Group) &&
        form.Tier >= rule.SynergyTier && form.Grade >= rule.SynergyGrade &&
        hero.Level >= rule.SynergyLevel &&
        (int?)JsonNode.Parse(hero.DetailsJson)?["aLv"] >= rule.SynergyAwakening;

    private void ValidateDelivery(IEnumerable<GiantBossReward> rewards)
    {
        foreach (var row in rewards)
        {
            var choices = row.Pool == 0 ? [row.Reward] : content.RewardPools[row.Pool];
            if (choices.Any(reward => !inventory.CanGrantFixed(reward.Type, reward.Value)))
                throw new InvalidDataException("A Giant Boss reward cannot be delivered by the current item catalog.");
        }
    }

    private List<WarReward> AwardCycle(Account account, IEnumerable<IGrouping<int, GiantBossReward>> positions,
        Dictionary<int, int> counts, Dictionary<long, AccountItem> items)
    {
        var grants = new List<WarReward>();
        foreach (var position in positions)
        {
            var available = position.Where(row => Remaining(row.Limit, counts) > 0).ToArray();
            if (available.Length == 0) continue;
            var row = available[next(available.Length)];
            WarReward reward;
            if (row.Pool == 0)
                reward = row.Reward with { Quantity = row.Minimum + next(row.Maximum - row.Minimum + 1) };
            else
            {
                var pool = content.RewardPools[row.Pool];
                reward = pool[next(pool.Length)];
            }
            var quantity = Math.Min(reward.Quantity, Remaining(row.Limit, counts));
            if (quantity == 0) continue;

            foreach (var item in inventory.GrantFixed(account, reward.Type, reward.Value, quantity))
                items[item.InstanceId] = item;
            if (row.Limit != 0) counts[row.Limit] = checked(counts.GetValueOrDefault(row.Limit) + quantity);
            grants.Add(reward with { Quantity = quantity });
        }
        return grants;
    }

    private int Remaining(int limit, IReadOnlyDictionary<int, int> counts) =>
        limit == 0 ? int.MaxValue : Math.Max(0, content.RewardLimits[limit] - counts.GetValueOrDefault(limit));
}
