using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record HiddenStoryDay(int Group, int Dungeon, int OpenLimit, int JoinLimit, int DailyRewardGroup);
public sealed record HiddenStoryDungeon(int Id, int Chapter, int Grade, int ClearLimit, int PointTarget, int Duration, int RewardGroup);
public sealed record HiddenStoryDrop(int Type, int Item, int Minimum, int Maximum)
{
    public int Weight { get; init; } = WeightedRewardChoice.UniformWeight;
}

public sealed record HiddenStoryContent(int UnlockStage, IReadOnlyDictionary<int, HiddenStoryDay> Days,
    IReadOnlyDictionary<int, WarReward> OpeningPrices,
    IReadOnlyDictionary<(int Chapter, int Grade), HiddenStoryDungeon> Dungeons,
    ILookup<(int Group, int Kind, int Step), HiddenStoryDrop> ClearDrops,
    ILookup<(int Chapter, int Step), WarReward> FirstRewards,
    ILookup<(int Group, int Count), WarReward> DailyRewards,
    IReadOnlyDictionary<int, ShopReward[]> Draws)
{
    internal static HiddenStoryContent Load(JsonObject data)
    {
        IEnumerable<JsonObject> Rows(string name) => data[name]!.AsArray().Select(row => row!.AsObject());
        static int Number(JsonObject row, string name) => (int)row[name]!;
        static WarReward Reward(JsonObject row) =>
            new(Number(row, "rewardType"), Number(row, "rewardValue"), Number(row, "rewardQty"));
        var groups = Rows("STORY_HIDDEN_DUNGEON_GROUP").ToDictionary(row => Number(row, "hiddenDungeonGroup"),
            row => Number(row, "hiddenDungeonId"));
        var days = Rows("STORY_HIDDEN").ToDictionary(row => Number(row, "day"), row => new HiddenStoryDay(
            Number(row, "groupId"), groups[Number(row, "hiddenDungeonGroup")], Number(row, "dailyOpenLimit"),
            Number(row, "dailyEnterLimit"), Number(row, "achieveRewardGroup")));
        var opening = Rows("STORY_HIDDEN_DUNGEON_GRADE").ToDictionary(row => Number(row, "GRADE"), row =>
            new WarReward(Number(row, "OPEN_PRICE_TYPE"), Number(row, "OPEN_PRICE_VALUE"), Number(row, "OPEN_PRICE_QTY")));
        var dungeons = Rows("STORY_HIDDEN_DUNGEON_INFO").Select(row => new HiddenStoryDungeon(Number(row, "id"),
            Number(row, "hiddenDungeonId"), Number(row, "grade"), Number(row, "limitClearCnt"),
            Number(row, "achievePointMax"), Number(row, "openTime"), Number(row, "rewardGroup")))
            .ToDictionary(row => (row.Chapter, row.Grade));
        var clear = Rows("STORY_HIDDEN_REWARD").ToLookup(row =>
            (Number(row, "rewardGroup"), Number(row, "type"), Number(row, "step")), row =>
            new HiddenStoryDrop(Number(row, "rewardType"), Number(row, "rewardValue"),
                Number(row, "rewardQtyMin"), Number(row, "rewardQtyMax")));
        var first = Rows("STORY_HIDDEN_REWARD_FIRST").ToLookup(row => (Number(row, "chapter"), Number(row, "step")), Reward);
        var daily = Rows("STORY_HIDDEN_REWARD_ACHIEVE").ToLookup(row => (Number(row, "achieveRewardGroup"),
            Number(row, "achieveCnt")), Reward);
        var draws = data["hiddenStoryDraws"]!.Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        return new((int)data["storyHiddenUnlockStage"]!, days, opening, dungeons, clear, first, daily, draws);
    }
}
