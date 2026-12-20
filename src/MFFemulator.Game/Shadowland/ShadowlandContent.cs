using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Shadowland;

public sealed record ShadowlandStage(int Id, int Step, int Type, int ClearTickets, IReadOnlyList<WarReward> Rewards);
public sealed record ShadowlandFloor(int Number, IReadOnlyList<ShadowlandStage> Stages, WarReward? FirstReward = null);
public sealed record ShadowlandTokenBenefit(int Ability, int RegularExtra, int InfinitePercent);
public sealed record ShadowlandQuest(int Pool, int MinimumGrade, int RequiredHeroes, int[] StageTypes, WarReward[] Candidates);

public sealed record ShadowlandContent(IReadOnlyDictionary<int, ShadowlandFloor> Regular,
    IReadOnlyDictionary<int, ShadowlandFloor> Challenge, IReadOnlyDictionary<int, IReadOnlyList<WarReward>> InfiniteFirstRewards,
    int LastRegularFloor, int ChallengeUnlockFloor, int TokenItem, int InfiniteTokenPerSurvivor,
    int InfiniteChangePrice, int InfiniteChangeIncrease, int SkipLastFloor)
{
    public IReadOnlyDictionary<int, int> VipResetAllowances { get; init; } = new Dictionary<int, int>();
    public IReadOnlyDictionary<int, ShopReward[]> Draws { get; init; } = new Dictionary<int, ShopReward[]>();
    public IReadOnlyDictionary<int, ShadowlandStage> InfiniteStages { get; init; } = new Dictionary<int, ShadowlandStage>();
    public ShadowlandTokenBenefit? TokenBenefit { get; init; }
    public ShadowlandQuest? Quest { get; init; }
    public int[]? QuestWeights { get; init; }
    public IReadOnlyDictionary<int, int>? InfiniteStageWeights { get; init; }

    public static ShadowlandContent Load(string path, ItemIndexContent index)
    {
        using var file = File.OpenRead(path);
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        var document = JsonNode.Parse(stream)!.AsObject();
        if ((int?)document["schemaVersion"] != 1 || (string?)document["sourceVersion"] != index.ClientVersion ||
            !string.Equals((string?)document["bundleSha256"], index.Source.BundleSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{path}: Shadowland content source differs from the active item index.");
        var data = document["shadowland"]!.AsObject();
        var config = document["config"]!.AsObject();
        var stageRows = Rows(data, "STAGE").ToDictionary(row => Number(row, "stageId"));
        var rewardRows = Rows(data, "SHADOWLAND_REWARD").ToDictionary(row =>
            (Number(row, "REWARD_GROUP"), Number(row, "REWARD_ID")));
        var stageGroups = Rows(data, "SHADOWLAND_STAGE").ToLookup(row => Number(row, "STAGE_GROUP"));
        var regular = Rows(data, "SHADOWLAND_FLOOR").Select(row =>
        {
            var rewardGroup = Number(row, "REWARD_GROUP");
            var stages = stageGroups[Number(row, "STAGE_GROUP")].Select(stage => MakeStage(
                Number(stage, "STAGE_ID"), Number(stage, "STEP"), rewardGroup)).OrderBy(stage => stage.Step).ToArray();
            if (stages.Length != Number(row, "STAGE_SELECT_COUNT") || stages.Select(stage => stage.Step).Distinct().Count() != stages.Length)
                throw new InvalidDataException($"{path}: Shadowland floor candidate count or steps disagree.");
            return new ShadowlandFloor(Number(row, "FLOOR_ID"), stages, new(Number(row, "FIRST_CLEAR_REWARD_TYPE"),
                Number(row, "FIRST_CLEAR_REWARD_VALUE"), Number(row, "FIRST_CLEAR_REWARD_QTY")));
        }).ToDictionary(floor => floor.Number);
        var challenge = Rows(data, "SHADOWLAND_CHALLENGE_FLOOR").Select(row =>
            new ShadowlandFloor(Number(row, "CHALLENGE_FLOOR_ID"), [MakeStage(Number(row, "STAGE_ID"), 1,
                Number(row, "REWARD_GROUP"))])).ToDictionary(floor => floor.Number);
        var infinite = Rows(data, "SHADOWLAND_INFINITE_REWARD").ToDictionary(row => Number(row, "rewardId"),
            row => (IReadOnlyList<WarReward>)Enumerable.Range(1, 2).Select(slot => new WarReward(
                Number(row, $"rewardType{slot}"), Number(row, $"rewardValue{slot}"), Number(row, $"rewardQty{slot}")))
                .Where(reward => reward.Type != 0 && reward.Quantity > 0).ToArray());
        var last = Number(config, "SHADOWLAND_NORMAL_LAST_FLOOR");
        if (!Enumerable.Range(1, last).ToHashSet().SetEquals(regular.Keys) || challenge.Count == 0 ||
            !Enumerable.Range(1, challenge.Count).ToHashSet().SetEquals(challenge.Keys))
            throw new InvalidDataException($"{path}: Shadowland floor sequence is incomplete.");
        var quest = data["quest"]?.Deserialize<ShadowlandQuest>(JsonSerializerOptions.Web);
        if (quest is not null && (quest.Pool <= 0 || quest.MinimumGrade <= 0 || quest.RequiredHeroes <= 0 ||
            quest.StageTypes.Length == 0 || quest.Candidates.Length == 0 || quest.Candidates.Distinct().Count() != quest.Candidates.Length ||
            quest.Candidates.Any(reward => reward.Quantity <= 0 || reward is not ({ Type: 3, Value: 0 } or { Type: 100, Value: > 0 }))))
            throw new InvalidDataException($"{path}: invalid Shadowland quest definition.");
        return new(regular, challenge, infinite, last, Number(config, "SHADOWLAND_CHALLENGE_UNLOCK_FLOOR"),
            Number(config, "SHADOWLAND_TOKEN_ITEMID"), Number(config, "SHADOWLAND_CLEAR_POINT"),
            Number(config, "SHADOWLAND_STAGE_CHANGE_PRICE"), Number(config, "SHADOWLAND_STAGE_CHANGE_PRICE_ADD"),
            Number(config, "SHADOWLAND_AUTO_RELAY_SKIP"))
        {
            VipResetAllowances = data["vipResets"]?.Deserialize<Dictionary<int, int>>() ?? new(),
            Draws = data["shadowlandDraws"]?.Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web) ?? new(),
            TokenBenefit = data["tokenBenefit"]?.Deserialize<ShadowlandTokenBenefit>(JsonSerializerOptions.Web),
            Quest = quest,
            // Do not infer selection weights from SHADOWLAND_STAGE.PROB, which is zero in all source rows.
            InfiniteStages = (bool?)data["useUniformInfiniteStages"] == true
                ? regular.Values.SelectMany(floor => floor.Stages).ToDictionary(stage => stage.Id) : new Dictionary<int, ShadowlandStage>(),
        };

        ShadowlandStage MakeStage(int id, int step, int rewardGroup)
        {
            var rewards = rewardRows[(rewardGroup, step)];
            if (Number(rewards, "RANDOM_PICK_ID_1") != 0 || Number(rewards, "RANDOM_PICK_ID_2") != 0)
                throw new InvalidDataException($"{path}: Shadowland stage {id} has an unmapped independent draw column.");
            return new(id, step, Number(stageRows[id], "stageType"), Number(stageRows[id], "clearTicketConsumption"), Enumerable.Range(1, 3).Select(slot =>
                new WarReward(Number(rewards, $"REWARD_TYPE_{slot}"), Number(rewards, $"REWARD_VALUE_{slot}"),
                    Number(rewards, $"REWARD_QTY_{slot}"))).Where(reward => reward.Type != 0 && reward.Quantity > 0).ToArray());
        }
    }

    private static IEnumerable<JsonObject> Rows(JsonObject data, string table) => data[table]!.AsArray().OfType<JsonObject>();
    private static int Number(JsonObject data, string field) => (int)data[field]!;
}
