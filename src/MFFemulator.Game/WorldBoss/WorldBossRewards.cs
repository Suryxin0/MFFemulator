using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.WorldBoss;

public sealed partial class WorldBossService
{
    // The user-approved local quantities are bounded by legacy Legend wins.
    // Current-version reward rows decide whether each material is applicable.
    private static readonly IReadOnlyDictionary<int, (int Minimum, int Maximum)> LegendAmounts =
        new Dictionary<int, (int, int)>
        {
            [1330001] = (31, 31), [1330002] = (18, 34), [9831] = (13, 22), [9931] = (2, 3),
            [1070001] = (93, 95), [1020005] = (31, 33), [1110001] = (119, 119), [1120001] = (41, 41),
            [1140002] = (28, 31), [1140003] = (23, 34), [1140001] = (28, 35), [2001] = (10, 10),
        };
    private static readonly IReadOnlyDictionary<int, int> DailyLegendAmounts = new Dictionary<int, int>
    {
        [1330001] = 31, [1330002] = 8, [9831] = 8, [1140002] = 14,
    };

    private void AwardOrdinary(Account account, JsonObject progress, WorldBossStage stage, bool isToday,
        RewardDelivery normal, RewardDelivery daily, long now)
    {
        var normalRows = content.Rewards[(stage.RewardGroup, 0)].Distinct().ToArray();
        var dailyRows = isToday ? content.Rewards[(stage.RewardGroup, 2)].Distinct().ToArray() : [];
        AwardCommon(account, stage, normalRows, normal, now, today: false);
        AwardCommon(account, stage, dailyRows, daily, now, today: true);
        if (content.DailyType(stage) != 0) AwardRecord(account, progress, normalRows, normal, now);
        if (Roll(20) < content.RareChance)
        {
            var eligible = normalRows.Concat(dailyRows).Distinct().Where(IsRare).ToArray();
            if (eligible.Length == 0) return;
            var selected = eligible[Roll(eligible.Length)];
            var reward = content.RarePicks.TryGetValue(selected.Pool, out var candidates)
                ? WeightedRewardChoice.Pick(candidates, content.RarePickWeights.GetValueOrDefault(selected.Pool), Roll)
                : new(selected.Type, selected.Value, 1);
            Deliver(account, reward, normalRows.Contains(selected) ? normal : daily, now);
        }
    }

    private void AwardCommon(Account account, WorldBossStage stage, RaidRewardCandidate[] candidates, RewardDelivery result,
        long now, bool today)
    {
        foreach (var row in candidates)
        {
            if (row.Type == 300 && content.ChipPools.Contains(row.Value))
                Deliver(account, new(row.Type, row.Value, 1), result, now);
            if (row.Type == 100 && CommonQuantity(stage, row.Value, today) is { } quantity)
                Deliver(account, new(row.Type, row.Value, quantity), result, now);
        }
    }

    private int? CommonQuantity(WorldBossStage stage, int item, bool today)
    {
        // These expressly confirmed quantities apply when the current stage lists the item.
        if (content.HeroFragments.Contains(item) || item == 9832) return 5;
        if (item == 9932) return 1;
        if (today && DailyLegendAmounts.TryGetValue(item, out var fixedQuantity)) return Scale(stage, fixedQuantity);
        if (!LegendAmounts.TryGetValue(item, out var amount)) return null;
        return Scale(stage, amount.Minimum + Roll(amount.Maximum - amount.Minimum + 1));
    }

    private bool IsRare(RaidRewardCandidate candidate) =>
        candidate.Type == 300 && content.Draws.ContainsKey(candidate.Value) && !content.ChipPools.Contains(candidate.Value) ||
        candidate.Type == 100 && content.RareItems.Contains(candidate.Value) ||
        candidate.Pool > 0 && content.RarePicks.ContainsKey(candidate.Pool);

    private static int Scale(WorldBossStage stage, int amount)
    {
        var percent = stage.Type switch { 0 => 25, 1 => 50, 2 => 75, 5 => 125, 6 => 150, _ => 100 };
        return Math.Max(1, checked(amount * percent) / 100);
    }

    private void AwardRecord(Account account, JsonObject progress, RaidRewardCandidate[] candidates, RewardDelivery result, long now)
    {
        var direct = candidates.FirstOrDefault(row => row.Type == 100 && content.BookItems.Contains(row.Value))?.Value;
        var pool = candidates.Select(row => content.BookPools.GetValueOrDefault(row.Pool)).FirstOrDefault(items => items is not null);
        if (direct is null && pool is null) return;
        var count = (int?)progress["bonusCount"] ?? 0;
        var obtained = Roll(10) < content.RecordChance &&
            Deliver(account, new(100, direct ?? DrawRecord(pool!), 1), result, now);
        progress["bonusCount"] = obtained ? 0 : Math.Min(content.BonusLimit, count + 1);
    }

    private int DrawRecord(RaidBook[] pool)
    {
        var roll = Roll(pool.Sum(book => book.Weight));
        foreach (var book in pool)
        {
            roll -= book.Weight;
            if (roll < 0) return book.Item;
        }
        throw new InvalidDataException("Titan's Record weights did not cover the draw.");
    }

    private int Roll(int count) => draw?.Invoke(count) ?? RandomNumberGenerator.GetInt32(count);

    private void AwardExperience(Account account, JsonObject progress, WorldBossStage stage, bool isToday,
        RewardDelivery result, long now)
    {
        var increment = stage.Difficulty + 9;
        progress["points"] = checked(((long?)progress["points"] ?? 0) + Scale(stage, 30 * increment));
        if (content.DailyType(stage) == 0) return;
        var master = Object(Object(progress, "masters"), Key(stage.Group));
        var previous = (long?)master["points"] ?? 0;
        var points = checked(previous + (isToday ? 2 : 1) * Scale(stage, 10 * increment));
        foreach (var level in content.MasterLevels[stage.Group].Where(level => level.Points > previous && level.Points <= points))
            if (level.Reward is { } reward) Deliver(account, reward, result, now);
        master["points"] = points;
    }

    private static void RecordBest(JsonObject progress, int group, int score, IReadOnlyList<long> heroes)
    {
        var master = Object(Object(progress, "masters"), Key(group));
        if ((int?)master["best"] >= score) return;
        master["best"] = score;
        master["bestHeroes"] = JsonSerializer.SerializeToNode(heroes);
    }

    private bool Deliver(Account account, WarReward reward, RewardDelivery result, long now, bool byMail = false)
    {
        if (reward.Type == 300)
        {
            if (!mailbox.SupportsRandomPool(reward.Value)) return false;
            mailbox.QueueRandom(account, 1, now, int.MaxValue, reward.Value);
            result.Mailed = true;
        }
        else if (byMail)
        {
            var attachment = new MailReward(reward.Type, reward.Value, reward.Quantity);
            if (!mailbox.SupportsShopReward(attachment)) return false;
            mailbox.QueueNormal(account, 1, now, int.MaxValue, attachment);
            result.Mailed = true;
        }
        else
        {
            if (!inventory.CanGrantFixed(reward.Type, reward.Value)) return false;
            result.Items.AddRange(inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity));
            result.Direct = true;
        }
        result.Rewards.Add(reward);
        return true;
    }

    private sealed class RewardDelivery
    {
        public List<WarReward> Rewards { get; } = [];
        public List<AccountItem> Items { get; } = [];
        public bool Direct { get; set; }
        public bool Mailed { get; set; }

        public RaidRewardResult Result() => new(Rewards, Items, Mailed ? (Direct ? 3 : 2) : 0);
    }
}
