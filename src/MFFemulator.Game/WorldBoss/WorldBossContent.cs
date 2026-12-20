using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.WorldBoss;

public enum RaidUnlock { Available, PreviousRaid, Mission, Stage }

public sealed record WorldBossStage(int RaidId, int StageId, int Group, int Type, int Difficulty,
    RaidUnlock Unlock, int Requirement, int UnlockPrice, int RewardGroup, int StageType);

public sealed record WorldBossMission(int Id, int Condition, int Value, int Argument, int Target, WarReward[] Rewards);

public sealed record WorldBossLevel(int Level, long Points, WarReward? Reward = null);
public sealed record RaidRewardCandidate(int Type, int Value, int Pool);
public sealed record RaidBook(int Item, bool Favored)
{
    public int Weight { get; init; } = Favored ? 2 : 1;
}
public sealed record RaidDailyRules(int InitialCost, int CostIncrement, int MaximumAttempts);
public sealed record RaidRankRules(int Maximum, int PageSize);
public sealed record RaidPotentialOutcome(int Points, int Weight);
public sealed record RaidPotentialRule(int Group, int Grade, RaidPotentialOutcome[] Outcomes);
public sealed record RaidAssistRules(int Tier, int Grade, int Mastery, int Level, int PotentialRate);

public sealed record WorldBossContent(IReadOnlyDictionary<int, WorldBossStage> Stages,
    ILookup<int, WorldBossMission> Missions, ILookup<(int Group, int Category), RaidRewardCandidate> Rewards,
    IReadOnlyList<WorldBossLevel> Levels, ILookup<int, WorldBossLevel> MasterLevels,
    IReadOnlyDictionary<int, int[]> AbilityGroups,
    IReadOnlyDictionary<(int Group, int Grade), RaidPotentialRule> PotentialSearch,
    RaidAssistRules? LegendAssist, RaidAssistRules? MythicAssist,
    IReadOnlySet<int> SpecialIcons, IReadOnlySet<int> BookItems, IReadOnlyDictionary<int, RaidBook[]> BookPools,
    IReadOnlyDictionary<int, ShopReward[]> Draws, IReadOnlyDictionary<int, WarReward[]> RarePicks,
    IReadOnlySet<int> ChipPools, IReadOnlySet<int> HeroFragments, IReadOnlySet<int> RareItems,
    RaidDailyRules Daily, RaidRankRules Rank, int BonusLimit, int BonusSelector,
    int DailyRewardLimit, int DeckLength, int UltimateType, int FirstLegendType, int LastLegendType, int MythicType)
{
    public int RareChance { get; init; } = 1;
    public int RecordChance { get; init; } = 1;
    public IReadOnlyDictionary<int, int[]> RarePickWeights { get; init; } = new Dictionary<int, int[]>();

    public static WorldBossContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        if (root.GetProperty("schemaVersion").GetInt32() != 1 ||
            root.GetProperty("sourceVersion").GetString() != items.ClientVersion ||
            !string.Equals(root.GetProperty("bundleSha256").GetString(), items.Source.BundleSha256,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("World Boss and inventory content are from different bundles.");

        var config = root.GetProperty("config");
        var data = root.GetProperty("worldBoss");
        JsonElement.ArrayEnumerator Rows(string name) => data.GetProperty(name).EnumerateArray();
        static int Number(JsonElement row, string name) => row.GetProperty(name).GetInt32();
        var stageTypes = Rows("STAGE").ToDictionary(row => Number(row, "stageId"), row => Number(row, "stageType"));
        var stages = Rows("WORLD_BOSS_SET").Select(row => new WorldBossStage(Number(row, "RaidId"),
            Number(row, "StageId"), Number(row, "RaidGroupId"), Number(row, "RaidType"), Number(row, "Difficulty"),
            (RaidUnlock)Number(row, "UnlockType"), Number(row, "UnlockValue1"), Number(row, "UnlockValue2"),
            Number(row, "RewardGroup"), stageTypes[Number(row, "StageId")])).ToDictionary(stage => stage.RaidId);
        var missions = Rows("ACHIEVEMENTS").ToLookup(row => Number(row, "groupId"), row =>
            new WorldBossMission(Number(row, "id"), Number(row, "acheieveType"), Number(row, "value1"),
                Number(row, "value2"), Number(row, "complete"), row.GetProperty("rewards").EnumerateArray()
                    .Select(reward => new WarReward(Number(reward, "Type"), Number(reward, "value"), Number(reward, "qty")))
                    .ToArray()));
        var rewards = Rows("WORLD_BOSS_REWARD").ToLookup(row => (Number(row, "RewardGroup"), Number(row, "Type")), row =>
            new RaidRewardCandidate(Number(row, "RewardType"), Number(row, "RewardValue"), Number(row, "RandomReward")));
        var fixedFirst = rewards.Where(group => group.Key.Item2 == 1).SelectMany(group => group)
            .Where(row => row.Type == 100).Select(row => row.Value).ToHashSet();
        var icons = items.Items.Where(row => row.ItemType == 324 && fixedFirst.Contains(row.ItemId)).Select(row => row.ItemId).ToHashSet();
        var levels = Rows("WORLD_BOSS_LEVEL").Select(row => new WorldBossLevel(Number(row, "RaidLevel"), Number(row, "Exp")))
            .OrderBy(row => row.Points).ToArray();
        var masters = Rows("WORLD_BOSS_MASTER_LEVEL").OrderBy(row => Number(row, "masterExp"))
            .ToLookup(row => Number(row, "groupId"), row => new WorldBossLevel(Number(row, "masterLevel"), Number(row, "masterExp"),
                new WarReward(Number(row, "rewardType"), Number(row, "rewardValue"), Number(row, "rewardQty"))));
        var abilityGroups = data.TryGetProperty("raidAbilities", out var dynamicAbilities)
            ? dynamicAbilities.Deserialize<Dictionary<int, int[]>>() ?? new() : new Dictionary<int, int[]>();
        var search = data.TryGetProperty("potentialSearch", out var searchRows)
            ? searchRows.Deserialize<RaidPotentialRule[]>(JsonSerializerOptions.Web) ?? [] : [];
        var daily = Number(config, "RAID_HARD_REWARD_GET_COUNT");
        var deckLength = Number(config, "RAID_DECK_LENGTH");
        var dayRules = new RaidDailyRules(Number(config, "DAILYBOSS_RESET_COST_START"),
            Number(config, "DAILYBOSS_RESET_COST_ADD"), Number(config, "DAILYBOSS_RESET_AUTO_COUNT"));
        var rank = new RaidRankRules(Number(config, "WORLD_BOSS_RANK_MAX"), Number(config, "WORLD_BOSS_RANK_DIVISION"));
        var bonusLimit = Number(config, "WORLD_BOSS_BONUS_REWARD_COUNT");
        var bonusSelector = Number(config, "WORLD_BOSS_BONUS_REWARD_ID");
        var books = data.GetProperty("bookItems").Deserialize<HashSet<int>>()!;
        var bookPools = data.GetProperty("bookPools").Deserialize<Dictionary<int, RaidBook[]>>(JsonSerializerOptions.Web)!;
        var draws = data.GetProperty("draws").Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        var rarePicks = data.GetProperty("rarePicks").Deserialize<Dictionary<int, WarReward[]>>(JsonSerializerOptions.Web)!;
        var chipPools = data.GetProperty("chipPools").Deserialize<HashSet<int>>()!;
        var fragments = items.Items.Where(row => row.ItemType == 100).Select(row => row.ItemId).ToHashSet();
        var rares = items.Items.Where(row => row.ItemType is 7 or 122 or 126).Select(row => row.ItemId).ToHashSet();
        RaidAssistRules? Assist(string mode)
        {
            if (!config.TryGetProperty($"WORLD_BOSS_{mode}_POTENTIAL_SUB", out var rate)) return null;
            var stem = $"WORLD_BOSS_{mode}_HERO_SUB_";
            return new RaidAssistRules(Number(config, stem + "TIER"), Number(config, stem + "GRADE"),
                Number(config, stem + "AWAKENING"), Number(config, stem + "LEVEL"), rate.GetInt32());
        }
        if (stages.Count == 0 || levels.Length == 0 || daily <= 0 || dayRules.MaximumAttempts <= 0 || dayRules.InitialCost <= 0 ||
            dayRules.CostIncrement <= 0 || rank.Maximum <= 0 || rank.PageSize <= 0 || bonusLimit <= 0 ||
            books.Count == 0 || bookPools.Count == 0 || bookPools.Values.Any(pool => !books.SetEquals(pool.Select(row => row.Item))) ||
            draws.Count == 0 || draws.Values.Any(pool => pool.Length == 0 || pool.Sum(row => row.Weight) != 1_000_000) ||
            !chipPools.IsSubsetOf(draws.Keys) || rarePicks.Values.Any(pool => pool.Length == 0 ||
                pool.Any(row => row.Type != 100 || row.Quantity <= 0 || !rares.Contains(row.Value))) ||
            stages.Values.Any(stage => !Enum.IsDefined(stage.Unlock) ||
                stage.Unlock == RaidUnlock.PreviousRaid && !stages.ContainsKey(stage.Requirement) ||
                stage.Unlock == RaidUnlock.Mission && !missions.Contains(stage.Requirement)) || deckLength <= 0 ||
            search.Any(row => row.Outcomes.Length == 0 || row.Outcomes.Sum(outcome => (long)outcome.Weight) != 1_000_000 ||
                row.Outcomes.Any(outcome => outcome.Points <= 0 || outcome.Weight <= 0)))
            throw new InvalidDataException("World Boss stage progression or daily limit is incomplete.");
        return new(stages, missions, rewards, levels, masters, abilityGroups,
            search.ToDictionary(row => (row.Group, row.Grade)), Assist("LEGEND"), Assist("MYTHIC"),
            icons, books, bookPools, draws, rarePicks, chipPools, fragments, rares, dayRules, rank, bonusLimit, bonusSelector,
            daily, deckLength, 2, 4, 5, 6);
    }

    public int RaidLevel(long points) => (Levels.FirstOrDefault(row => row.Points > points) ?? Levels[^1]).Level;

    public int MasterLevel(int group, long points) =>
        MasterLevels[group].LastOrDefault(row => row.Points <= points)?.Level ?? 1;

    public bool IsLegendOrMythic(WorldBossStage stage) => stage.Type >= FirstLegendType && stage.Type <= MythicType;

    public bool IsLegend(WorldBossStage stage) => stage.Type >= FirstLegendType && stage.Type <= LastLegendType;

    public int DailyType(WorldBossStage stage) => stage.Type == UltimateType ? 1 :
        IsLegend(stage) ? 2 : stage.Type == MythicType ? 3 : 0;
}
