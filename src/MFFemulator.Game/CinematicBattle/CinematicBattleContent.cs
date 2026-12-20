using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.CinematicBattle;

public sealed record CinematicStage(int StageId, int ThemeId, int HeroGroupId, int CostumeGroupId, int HeroGift,
    int HeroGrowReward, int BonusGroup, int MaximumBattleScore, int Prerequisite, bool Extreme);

public sealed record CinematicDailyReward(int HeroGrowReward, int HeroGrade, int HeroTier, int CostumeGrade,
    int RewardGrade, int RewardType, int RewardValue, int RewardQty)
{
    public ShopReward Reward => new(RewardType, RewardValue, RewardQty);
}

public sealed record CinematicBonus(int RewardId, int BonusGroup, int ConditionType, int ConditionValue,
    int ConditionGrade, int RewardType, int RewardValue, int RewardQty)
{
    public ShopReward Reward => new(RewardType, RewardValue, RewardQty);
}

public sealed record CinematicAchievement(int Id, int AcheieveType, int Value1, int Value2, int Complete);
public sealed record CinematicDeluxeOffer(int ThemeId, int GoodsId, int AbilityId, ShopReward Primary,
    ShopReward[] Contents, JsonElement ClientRow);

public sealed record CinematicBattleContent(int UnlockStage, int RewardCount, IReadOnlyDictionary<int, CinematicStage> Stages,
    ILookup<int, CinematicDailyReward> DailyRewards, ILookup<int, CinematicBonus> BonusRewards,
    IReadOnlyDictionary<int, CinematicAchievement> Achievements, IReadOnlyDictionary<int, ShopReward[]> Draws,
    IReadOnlyDictionary<int, CinematicDeluxeOffer> DeluxeOffers, IReadOnlySet<int> SpecialIcons)
{
    public static CinematicBattleContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var document = JsonDocument.Parse(gzip);
        var root = document.RootElement;
        if (Number(root, "schemaVersion") != 1 || root.GetProperty("sourceVersion").GetString() != items.ClientVersion ||
            !string.Equals(root.GetProperty("bundleSha256").GetString(), items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Legendary Battle content differs from the current item data.");

        var config = root.GetProperty("config");
        var content = root.GetProperty("cinematicBattle");
        var stages = content.GetProperty("STAGE").EnumerateArray().ToDictionary(row => Number(row, "stageId"));
        var scenarios = Rows<Scenario>(content, "CINEMATIC_BATTLE").ToDictionary(row => row.StageId, row =>
        {
            var stage = stages[row.StageId];
            return new CinematicStage(row.StageId, row.ThemeId, row.HeroGroupId, row.CostumeGroupId, row.HeroGift,
                row.HeroGrowReward, row.BonusGroup, row.MaxPoint, Number(stage, "requireClearStageId"),
                Number(stage, "stageAct") == 2);
        });
        var daily = Rows<CinematicDailyReward>(content, "CINEMATIC_BATTLE_REWARD").ToLookup(row => row.HeroGrowReward);
        var bonus = Rows<CinematicBonus>(content, "CINEMATIC_BATTLE_BONUS_REWARD").ToLookup(row => row.BonusGroup);
        var goals = Rows<CinematicAchievement>(content, "ACHIEVEMENTS").ToDictionary(row => row.Id);
        var draws = content.GetProperty("draws").Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        var deluxe = content.TryGetProperty("deluxeOffers", out var offers)
            ? offers.Deserialize<CinematicDeluxeOffer[]>(JsonSerializerOptions.Web)!.ToDictionary(row => row.ThemeId)
            : new Dictionary<int, CinematicDeluxeOffer>();
        var itemRewards = bonus.SelectMany(group => group).Where(row => row.RewardType == 100)
            .Select(row => row.RewardValue).ToHashSet();
        var icons = items.Items.Where(item => itemRewards.Contains(item.ItemId) && item.ItemType == 324 &&
            item.UseValue == item.ItemId).Select(item => item.ItemId).ToHashSet();
        if (scenarios.Count == 0 || scenarios.Count != stages.Count || stages.Values.Any(row => Number(row, "stageType") != 36) ||
            scenarios.Values.Any(row => row.Prerequisite != 0 && !scenarios.ContainsKey(row.Prerequisite) ||
                row.MaximumBattleScore <= 0 || !daily.Contains(row.HeroGrowReward) || !bonus.Contains(row.BonusGroup)) ||
            bonus.SelectMany(group => group).Any(row => row.ConditionType == 4 && !goals.ContainsKey(row.ConditionValue) ||
                row.RewardType == 300 && !draws.ContainsKey(row.RewardValue)) ||
            daily.SelectMany(group => group).Any(row => row.RewardType != 300 || !draws.ContainsKey(row.RewardValue)) ||
            draws.Values.Any(pool => pool.Length == 0 || pool.Sum(row => row.Weight) != 1_000_000 ||
                pool.Any(row => row.Weight < 0 || row.Quantity <= 0)) || deluxe.Values.Any(row =>
                row.GoodsId <= 0 || row.AbilityId <= 0 || row.Primary.Quantity != 1 ||
                row.Contents.Count(reward => reward.Type == 500) != 1 || row.Contents.Any(reward => reward.Quantity <= 0) ||
                Number(row.ClientRow, "id") != row.GoodsId || Number(row.ClientRow, "pT") != 1 ||
                !scenarios.Values.Any(stage => stage.Extreme && stage.ThemeId == row.ThemeId)))
            throw new InvalidDataException("Legendary Battle stage and reward rules do not match their data sources.");
        return new(Number(config, "CINEMATIC_UNLOCK_STAGE"), Number(config, "CINEMATIC_REWARD_COUNT"),
            scenarios, daily, bonus, goals, draws, deluxe, icons);
    }

    private static T[] Rows<T>(JsonElement content, string name) =>
        content.GetProperty(name).Deserialize<T[]>(JsonSerializerOptions.Web)!;

    private static int Number(JsonElement element, string key) => element.GetProperty(key).GetInt32();

    private sealed record Scenario(int StageId, int ThemeId, int HeroGroupId, int CostumeGroupId,
        int HeroGift, int HeroGrowReward, int BonusGroup, int MaxPoint);
}
