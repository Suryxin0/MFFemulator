using System.IO.Compression;
using System.Text.Json;
using System.Globalization;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Alliance;

public enum AllianceBattleMode
{
    Normal = 0, Extreme = 1, ExtremeRetry = 2, Legend = 3, LegendRetry = 4,
    NormalRetry = 5, Relay = 6, RelayRetry = 7,
}

public sealed record AllianceBattleStage(int Stage, int Group, int Chapter, AllianceBattleMode Mode, int[] Bosses);
public sealed record AllianceMob(int Id, int Score);
public sealed record AllianceScoreReward(long Score, WarReward Reward);
public enum AllianceWeekRewardKind { Rank = 1, Rate = 2, Mvp = 3 }
public sealed record AllianceWeekReward(AllianceWeekRewardKind Kind, int Minimum, int Maximum, WarReward[] Rewards);
public sealed record AllianceAttendReward(int RequiredMembers, WarReward Reward, int Gold, int Tokens, int Experience, int ShopExperience);
public sealed record AllianceDonation(int Gold, int Material, int Experience, int Points, int Tokens);
public sealed record AllianceSupportMaterial(int Id, int Item, int Target, int PerSupport, WarReward Reward);
public sealed record AllianceContent(
    int CreationGold, int RenameCrystals, int EmblemCrystals, int Token,
    int DonateItem, AllianceDonation GoldDonation, AllianceDonation MaterialDonation,
    IReadOnlyList<long> LevelThresholds, IReadOnlyList<long> ShopLevelThresholds,
    IReadOnlyList<AllianceAttendReward> Attendance,
    IReadOnlyDictionary<(int Group, int Chapter, AllianceBattleMode Mode), AllianceBattleStage> Stages,
    ILookup<int, AllianceScoreReward> ScoreRewards, IReadOnlyDictionary<int, AllianceMob[]> Mobs,
    IReadOnlyDictionary<int, ShopReward[]> Draws, IReadOnlyList<DominationTimer> DominationTimers,
    IReadOnlyDictionary<AllianceBattleMode, int> RetryGold,
    IReadOnlyDictionary<int, AllianceSupportMaterial> SupportMaterials, int DailyRequests, int DailySupport,
    IReadOnlyList<AllianceWeekReward> WeeklyRewards, AllianceDominationContent Domination)
{
    public static AllianceContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (Number(root, "schemaVersion") != 1 || root.GetProperty("sourceVersion").GetString() != items.ClientVersion ||
            !string.Equals(root.GetProperty("bundleSha256").GetString(), items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{path}: Alliance content differs from the active item index.");

        var tables = root.GetProperty("tables");
        var rules = root.GetProperty("config");
        int Rule(string key) => Number(rules, key);
        var stages = Rows(tables, "ALLIANCE_BATTLE").Select(row => new AllianceBattleStage(Number(row, "stageId"),
            Number(row, "battleGroup"), Number(row, "chapter"), (AllianceBattleMode)Number(row, "type"),
            row.GetProperty("mobIDs").EnumerateArray().Select(value => value.GetInt32()).Where(value => value > 0).ToArray()))
            .ToDictionary(stage => (stage.Group, stage.Chapter, stage.Mode));
        var scores = Rows(tables, "ALLIANCE_BATTLE_SCORE_REWARD")
            .ToLookup(row => Number(row, "StageId"), row => new AllianceScoreReward(Number(row, "Score"),
                new WarReward(Number(row, "RewardType"), Number(row, "RewardValue"), Number(row, "RewardQty"))));
        var weekly = Rows(tables, "ALLIANCE_BATTLE_RANK_REWARD").Where(row => Number(row, "groupId") == 0)
            .Select(row => new AllianceWeekReward((AllianceWeekRewardKind)Number(row, "rankType"), Number(row, "rankMin"),
                Number(row, "rankMax"), row.GetProperty("rewards").EnumerateArray()
                    .Select(reward => new WarReward(Number(reward, "Type"), Number(reward, "value"), Number(reward, "qty")))
                    .ToArray())).ToArray();
        var levels = Rows(tables, "ALLIANCE_LEVEL").OrderBy(row => Number(row, "ALLIANCE_LEVEL"))
            .Select(row => (long)Number(row, "EXP")).ToArray();
        var shop = tables.GetProperty("ALLIANCE_SHOP_LEVEL").GetProperty("list").EnumerateArray()
            .Select(row => row.GetInt64()).ToArray();
        var attendance = Rows(tables, "ALLIANCE_ATTEND").Select(row => new AllianceAttendReward(Number(row, "attendValue"),
                new WarReward(Number(row, "rewardType"), Number(row, "rewardValue"), Number(row, "rewardQty")),
                Number(row, "rewardGold"), Number(row, "rewardToken"), Number(row, "rewardAllianceExp"), Number(row, "rewardShopExp")))
            .OrderBy(row => row.RequiredMembers).ToArray();
        var mobs = root.GetProperty("stageMobs").Deserialize<Dictionary<int, AllianceMob[]>>(JsonSerializerOptions.Web)
            ?? throw new InvalidDataException($"{path}: missing Alliance mob scores.");
        var draws = root.GetProperty("draws").Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)
            ?? throw new InvalidDataException($"{path}: missing Alliance reward probabilities.");
        var dominationTimers = Rows(tables, "DOMINATION_TIMER").Select(row => new DominationTimer(
            Number(row, "combatTimeId"), Number(row, "combatTimeGroup"), ParseTime(row, "combatTimeStart"),
            ParseTime(row, "combatTimeEnd"))).ToArray();
        if (stages.Count == 0 || levels.Length == 0 || shop.Length == 0 || attendance.Length == 0 ||
            stages.Values.Any(stage => stage.Bosses.Length == 0 || !mobs.ContainsKey(stage.Stage) ||
                stage.Bosses.Except(mobs[stage.Stage].Select(mob => mob.Id)).Any()) ||
            weekly.Length == 0 || weekly.Any(tier => !Enum.IsDefined(tier.Kind) || tier.Maximum < tier.Minimum ||
                tier.Rewards.Length == 0 || tier.Rewards.Any(reward => reward.Quantity <= 0)) ||
            draws.Values.Any(pool => pool.Length == 0 || pool.Any(reward => reward.Weight < 0 || reward.Quantity <= 0) ||
                pool.Sum(reward => reward.Weight) != 1_000_000) || dominationTimers.Length == 0)
            throw new InvalidDataException($"{path}: incomplete Alliance stages or growth content.");
        var retryGold = new Dictionary<AllianceBattleMode, int>
        {
            [AllianceBattleMode.NormalRetry] = Rule("ALLIANCE_BATTLE_NORMAL_COST"),
            [AllianceBattleMode.ExtremeRetry] = Rule("ALLIANCE_BATTLE_CHALLENGE_COST"),
            [AllianceBattleMode.LegendRetry] = Rule("ALLIANCE_BATTLE_LEGEND_COST"),
            [AllianceBattleMode.RelayRetry] = Rule("ALLIANCE_BATTLE_INFINITY_COST"),
        };
        var itemIds = items.Items.Select(item => item.ItemId).ToHashSet();
        var materials = Rows(tables, "ALLIANCE_REQUEST_SUPPORT").Select(row =>
        {
            var reward = row.GetProperty("supportRewardItem");
            return new AllianceSupportMaterial(Number(row, "id"), Number(row, "requestItemId"),
                Number(row, "requestItemCount"), Number(row, "supportItemCount"),
                new WarReward(Number(reward, "Type"), Number(reward, "value"), Number(reward, "qty")));
        }).ToDictionary(rule => rule.Id);
        if (materials.Count == 0 || materials.Values.Any(rule => !itemIds.Contains(rule.Item) || rule.PerSupport <= 0 ||
                rule.Target <= 0 || rule.Target % rule.PerSupport != 0 || rule.Reward.Quantity <= 0 ||
                rule.Reward.Type != 100 || !itemIds.Contains(rule.Reward.Value)))
            throw new InvalidDataException($"{path}: incomplete Alliance support materials or rewards.");
        return new(Rule("AllianceCreationCost"), Rule("ALLIANCE_NAME_CHANGE_COST"), Rule("ALLIANCE_EMBLEM_CHANGE"),
            Rule("ALLIANCE_TOKEN_ITEMID"), Rule("ALLIANCE_ITEMID"),
            new(Rule("ALLIANCE_GOLD_DONATION"), 0, Rule("ALLIANCE_GOLD_EXP"), Rule("ALLIANCE_GOLD_POINT"), Rule("ALLIANCE_GOLD_TOKEN")),
            new(0, Rule("ALLIANCE_ITEM_DONATION"), Rule("ALLIANCE_ITEM_EXP"), Rule("ALLIANCE_ITEM_POINT"), Rule("ALLIANCE_ITEM_TOKEN")),
            levels, shop, attendance, stages, scores, mobs, draws, dominationTimers, retryGold,
            materials, Rule("ALLIANCE_REQUEST_COUNT"), Rule("ALLIANCE_SUPPORT_COUNT"), weekly,
            AllianceDominationContent.Load(tables, Rule("DOMINATION_TEAMSET_COUNT")));
    }

    public int Level(long experience) => Level(LevelThresholds, experience);
    public int ShopLevel(long experience) => Level(ShopLevelThresholds, experience);
    private static int Level(IReadOnlyList<long> thresholds, long experience) =>
        Math.Min(thresholds.Count, 1 + thresholds.Count(threshold => threshold > 0 && threshold <= experience));
    private static JsonElement.ArrayEnumerator Rows(JsonElement part, string table) => part.GetProperty(table).EnumerateArray();
    private static int Number(JsonElement row, string key) => row.GetProperty(key).GetInt32();
    private static TimeOnly ParseTime(JsonElement row, string key) =>
        TimeOnly.ParseExact(row.GetProperty(key).GetString()!, "H:mm", CultureInfo.InvariantCulture);
}
