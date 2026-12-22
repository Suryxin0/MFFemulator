using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.GiantBoss;

public sealed record GiantBossStage(int Id, int Day, int Stage, int Difficulty, int Participants, int Monster, int RewardGroup, int Energy);
public sealed record GiantBossDifficulty(int Difficulty, int Tier, int Grade, int Awakening, int Level, int Count, int RewardBoost, bool PersonalBuffs,
    int SynergyTier, int SynergyGrade, int SynergyAwakening, int SynergyLevel);
public sealed record GiantBossReward(int Id, int Group, WarReward Reward, int Minimum, int Maximum, int Pool, int Limit, int Label, int Order);
public sealed record GiantBossBonusHeroes(int Count, int Tier, int Grade, int Mastery, int Level);
public sealed record GiantBossContent(IReadOnlyDictionary<int, GiantBossStage> Stages,
    IReadOnlyDictionary<int, GiantBossDifficulty> Difficulties, IReadOnlyDictionary<int, int> RewardLimits,
    ILookup<int, GiantBossReward> Rewards, IReadOnlyDictionary<int, WarReward[]> RewardPools,
    GiantBossBonusHeroes BonusHeroes, int SavedDeckCount, int MaximumExtraRewards, int ArchivePiece)
{
    public const int StageType = 41;
    private static readonly TimeSpan GameOffset = TimeSpan.FromHours(9);

    public static GiantBossContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        if (Number(root, "schemaVersion") != 2 || root.GetProperty("sourceVersion").GetString() != items.ClientVersion ||
            !string.Equals(root.GetProperty("bundleSha256").GetString(), items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{path}: Giant Boss content differs from the active item index.");

        var stages = root.GetProperty("raids").EnumerateArray().Select(row => new GiantBossStage(Number(row, "id"),
            Number(row, "day"), Number(row, "stageId"), Number(row, "difficulty"), Number(row, "userNum"),
            Number(row, "mobId"), Number(row, "rewardGroupId"), Number(row, "energy"))).ToDictionary(row => row.Id);
        var difficulties = root.GetProperty("difficulties").EnumerateArray().Select(row => new GiantBossDifficulty(
            Number(row, "difficulty"), Number(row, "unlockTier"), Number(row, "unlockGrade"), Number(row, "unlockAwakening"),
            Number(row, "unlockLevel"), Number(row, "unlockValue"), Number(row, "rewardBoost"), Number(row, "personalBuffOnly") != 0,
            Number(row, "synergeTier"), Number(row, "synergeGrade"), Number(row, "synergeAwakening"), Number(row, "synergeLevel")))
            .ToDictionary(row => row.Difficulty);
        var rewards = root.GetProperty("rewards").EnumerateArray().Select(row =>
        {
            return new GiantBossReward(Number(row, "rewardId"), Number(row, "rewardGroupId"), Reward(row.GetProperty("rewardData")),
                Number(row, "rewardMinQty"), Number(row, "rewardMaxQty"), Number(row, "rewardRandomPick"),
                Number(row, "limitGroup"), Number(row, "rewardLabel"), Number(row, "rewardOrder"));
        }).ToLookup(row => row.Group);
        var pools = root.GetProperty("candidates").EnumerateObject().ToDictionary(
            pool => int.Parse(pool.Name, System.Globalization.CultureInfo.InvariantCulture),
            pool => pool.Value.EnumerateArray().Select(Reward).ToArray());
        var limits = root.GetProperty("limits").Deserialize<Dictionary<int, int>>() ??
            throw new InvalidDataException($"{path}: empty Giant Boss reward limits.");
        var config = root.GetProperty("config");
        var bonus = new GiantBossBonusHeroes(Number(config, "BONUS_COOP_ULTIMATE_QTY"), Number(config, "BONUS_COOP_ULTIMATE_TIER"),
            Number(config, "BONUS_COOP_ULTIMATE_GRADE"), Number(config, "BONUS_COOP_ULTIMATE_MASTERY"),
            Number(config, "BONUS_COOP_ULTIMATE_LEVEL"));
        var decks = Number(config, "COOP_ULTIMATE_TEAMSET_COUNT");
        var boosts = Number(config, "COOP_ULTIMATE_BOOST_MAX_COUNT");
        if (stages.Count == 0 || decks <= 0 || boosts < 0 || rewards.Count == 0 || bonus.Count <= 0 ||
            stages.Values.Any(stage => !difficulties.ContainsKey(stage.Difficulty) ||
                !rewards.Contains(stage.RewardGroup) || stage.Day is < 1 or > 7 || stage.Participants is < 1 or > 3) ||
            rewards.SelectMany(group => group).Any(row => row.Minimum < 0 || row.Minimum > row.Maximum ||
                row.Limit != 0 && !limits.ContainsKey(row.Limit) ||
                row.Pool != 0 && (!pools.TryGetValue(row.Pool, out var choices) || choices.Length == 0)) ||
            pools.Values.SelectMany(choices => choices).Any(reward => reward.Quantity <= 0))
            throw new InvalidDataException($"{path}: incomplete Giant Boss stages or reward groups.");
        var link = root.GetProperty("archive").EnumerateArray().Single(row =>
            Number(row, "obtainType") == 2 && Number(row, "obtainValue") == StageType);
        return new(stages, difficulties, limits, rewards, pools, bonus, decks, boosts, Number(link, "collectionId"));
    }

    public static int Day(long now) => (int)Date(now).DayOfWeek + 1;

    public static DateOnly Date(long now) => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(GameOffset).DateTime);

    private static WarReward Reward(JsonElement row) => new(Number(row, "Type"), Number(row, "value"), Number(row, "qty"));

    private static int Number(JsonElement row, string key) => row.GetProperty(key).GetInt32();
}
