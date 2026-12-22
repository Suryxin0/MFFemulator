using System.Text.Json;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Alliance;

public sealed record AllianceDominationArea(int Id, int Stage, int Points, bool StartingArea, int[] Adjacent, int[] NpcOrders);
public sealed record AllianceDominationRankReward(int Rank, int MinimumScore, int Experience, int ShopExperience, WarReward Reward);
public sealed record AllianceDominationOccupyReward(int Areas, WarReward Reward);
public sealed record AllianceDominationAttackReward(int Count, WarReward[] Rewards);

public sealed record AllianceDominationContent(int League, int SavedDeckCount, IReadOnlyDictionary<int, AllianceDominationArea> Areas,
    IReadOnlyList<AllianceDominationRankReward> RankRewards, IReadOnlyList<AllianceDominationOccupyReward> OccupyRewards,
    IReadOnlyList<AllianceDominationAttackReward> ContributionRewards, IReadOnlyList<AllianceDominationAttackReward> ParticipationRewards)
{
    // Local two-alliance matches use the original normal league map.
    private const int NormalLeague = 1;

    internal static AllianceDominationContent Load(JsonElement tables, int savedDeckCount)
    {
        IEnumerable<JsonElement> Rules(string name) => tables.GetProperty(name).EnumerateArray()
            .Where(row => Number(row, "leagueType") == NormalLeague);
        var adjacent = Rules("DOMINATION_APPROACH").ToLookup(row => Number(row, "areaId"), row => Number(row, "approachAreaId"));
        var npc = Rules("DOMINATION_MOB").ToLookup(row => Number(row, "areaId"), row => Number(row, "uid"));
        var areas = Rules("DOMINATION").Select(row =>
        {
            var id = Number(row, "areaId");
            return new AllianceDominationArea(id, Number(row, "stageId"), Number(row, "point"),
                Number(row, "startingArea") == 1, adjacent[id].Distinct().ToArray(), npc[id].Distinct().Order().ToArray());
        }).ToDictionary(row => row.Id);
        if (savedDeckCount <= 0 || areas.Values.Count(row => row.StartingArea) < 2 ||
            areas.Values.Any(row => row.Adjacent.Any(id => !areas.ContainsKey(id))))
            throw new InvalidDataException("The Alliance Domination map has unresolved starting areas or neighbors.");
        var rewards = tables.TryGetProperty("COMMON_REWARD", out var entries)
            ? entries.EnumerateArray().ToLookup(row => Number(row, "GroupId"),
                row => new WarReward(Number(row, "RewardType"), Number(row, "RewardValue"), Number(row, "RewardQty")))
            : null;
        AllianceDominationAttackReward[] AttackRewards(int type) => rewards is null ? [] :
            Rules("DOMINATION_ATTACK_REWARD").Where(row => Number(row, "attackType") == type).Select(row =>
                new AllianceDominationAttackReward(Number(row, "attackCount"), rewards[Number(row, "rewardGroupId")].ToArray()))
                .OrderBy(row => row.Count).ToArray();
        return new(NormalLeague, savedDeckCount, areas, Rules("DOMINATION_RANK_REWARD")
                .Select(row => new AllianceDominationRankReward(Number(row, "rank"), Number(row, "rankScore"), Number(row, "allianceExp"),
                    Number(row, "shopExp"), Reward(row))).ToArray(),
            Rules("DOMINATION_OCCUPY_REWARD").Select(row => new AllianceDominationOccupyReward(Number(row, "areaMin"), Reward(row)))
                .OrderByDescending(row => row.Areas).ToArray(), AttackRewards(1), AttackRewards(2));
    }

    public AllianceDominationRankReward? RankPrize(int rank, int score) =>
        RankRewards.Where(row => row.Rank == rank && score >= row.MinimumScore).MaxBy(row => row.MinimumScore);

    private static WarReward Reward(JsonElement row) =>
        new(Number(row, "rewardType"), Number(row, "rewardValue"), Number(row, "rewardQty"));
    private static int Number(JsonElement row, string key) => row.GetProperty(key).GetInt32();
}
