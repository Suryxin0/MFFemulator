using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Story;

public sealed record WarStage(int Id, int Type, int Chapter, int EnergyCost, int ClearTickets, int FirstPrerequisite,
    int SecondPrerequisite, int EpicQuestGroup)
{
    public bool IsEpicQuest => EpicQuestGroup > 0 || Type == 28;
}
public sealed record WarStageScore(int Points, int RewardPool);

public sealed record WarReward(int Type, int Value, int Quantity);
public sealed record DimensionStage(int Id, int Group, int Difficulty, int Stage, int RewardGroup, int HeroGroup);
public sealed record DimensionReward(int Kind, int Type, int Value, int Minimum, int Maximum, int RandomPool);
public sealed record DimensionMission(int Id, int Group, int AgentLevel, int Kind, int RequiredScore,
    int Next, WarReward Reward);
public sealed record DimensionHeroPick(int Group, int Weight, int Type, int Value);
public sealed record DynamicEpisode(int Id, int Chapter, int Story, int Stage, int RewardGroup,
    int Prerequisite, int SecondPrerequisite, int Team, int Type);
public sealed record DispatchSlot(int Chapter, int Slot, int RequiredStage);
public sealed record DispatchObjective(int Id, int Rank, int Condition, int Value1, int Value2, int Target);
public sealed record DispatchHeroTraits(int Class, int Gender, int Camp, int Species, IReadOnlyList<int> Abilities);
public sealed record EpicChapter(int Group, int StartHero, int OpenType, int Requirement, int RequiredTier, int DeluxeAbility);
public sealed record EpicQuest(int Id, int Group, int Condition, int Value1, int Value2, int Target,
    int Next, IReadOnlyList<WarReward> Rewards, IReadOnlyList<WarReward> DeluxeRewards);
public sealed record EpicResearch(int Id, int Group, int ItemType, int Item, int Quantity,
    int Kind, int Target, int SecondItemType, int SecondItem, int SkipUnits, int SkipPrice,
    int SecondSkipUnits, int SecondSkipPrice);
public sealed record EpicCollectionPart(int Id, int RequiredQuantity);
public sealed record DispatchGrowth(int Score, int ExperienceRate);
public sealed record DispatchLevel(int Level, int RequiredExperience, WarReward Reward);

public sealed record WarContent(
    IReadOnlyDictionary<int, WarStage> Stages,
    IReadOnlyDictionary<int, WarStageScore> Scores,
    IReadOnlyDictionary<int, DimensionStage> DimensionStages,
    ILookup<int, DimensionReward> DimensionRewards,
    IReadOnlyDictionary<int, DimensionMission> DimensionMissions,
    ILookup<int, DimensionHeroPick> DimensionHeroPicks,
    int DimensionHeroChangePrice,
    int DimensionHeroChangeIncrease,
    int DimensionTargetAttempts,
    int DimensionHiddenTicket,
    IReadOnlyDictionary<int, ShopReward[]> DimensionHiddenDraws,
    IReadOnlyDictionary<int, DynamicEpisode> Episodes,
    ILookup<int, WarReward> EpisodeRewards,
    ILookup<int, WarReward> FirstClearRewards,
    IReadOnlyDictionary<(int Chapter, int Slot), DispatchSlot> DispatchSlots,
    ILookup<int, DispatchObjective> DispatchObjectives,
    IReadOnlyDictionary<long, DispatchHeroTraits> DispatchHeroes,
    IReadOnlyList<DispatchGrowth> DispatchGrowth,
    IReadOnlyDictionary<int, DispatchLevel> DispatchLevels,
    IReadOnlyDictionary<int, EpicChapter> EpicChapters,
    IReadOnlyDictionary<int, EpicQuest> EpicQuests,
    ILookup<int, EpicResearch> EpicResearch,
    IReadOnlyDictionary<int, JsonObject> EpicHeroes,
    ILookup<int, EpicCollectionPart> EpicCollectionParts,
    IReadOnlyDictionary<int, WarReward> EpicCollectionRewards,
    IReadOnlyDictionary<(int StageType, int Chapter), int[]> EpicCollectionSources,
    IReadOnlySet<int> SpecialIcons,
    IReadOnlyDictionary<int, ShopReward[]> StoryBoxDraws)
{
    public static WarContent Load(string path, string sourceVersion, string bundleSha256)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var content = JsonNode.Parse(gzip)!.AsObject();
        if ((string?)content["sourceVersion"] != sourceVersion || (string?)content["bundleSha256"] != bundleSha256)
            throw new InvalidDataException("War content does not match the loaded client data.");

        IEnumerable<JsonObject> Rows(string name) => content[name]!.AsArray().Select(row => row!.AsObject());
        static int Number(JsonObject row, string key) => (int)row[key]!;
        static WarReward Reward(JsonObject row, string quantity = "rewardQty") =>
            new(Number(row, "rewardType"), Number(row, "rewardValue"), Number(row, quantity));

        var stages = Rows("STAGE").Select(row => new WarStage(Number(row, "stageId"), Number(row, "stageType"),
            Number(row, "chapter"), Number(row, "requireTicketCount_"), Number(row, "clearTicketConsumption"), Number(row, "requireClearStageId"),
            Number(row, "requireClearStageId2"), Number(row, "epicQuestGroupId"))).ToDictionary(row => row.Id);
        var dimension = Rows("FARMING_STAGE").Select(row => new DimensionStage(Number(row, "id"), Number(row, "groupId"),
            Number(row, "difficulty"), Number(row, "stageId"), Number(row, "rewardGroupId"),
            Number(row, "rewardHero"))).ToDictionary(row => row.Stage);
        var dimensionRewards = Rows("FARMING_REWARD").ToLookup(row => Number(row, "rewardGroupId"), row =>
            new DimensionReward(Number(row, "clearType"), Number(row, "clearRewardType"), Number(row, "clearRewardValue"),
                Number(row, "clearRewardMin"), Number(row, "clearRewardMax"), Number(row, "randomPickId")));
        var dimensionMissions = Rows("FARMING_MISSION").Select(row => new DimensionMission(Number(row, "missionId"),
            Number(row, "missionGroupId"), Number(row, "agentLevel"), Number(row, "missionType"),
            Number(row, "completeScore"), Number(row, "nextId"), Reward(row))).ToDictionary(row => row.Id);
        var heroPicks = Rows("FARMING_HERO_PICK_LIST").Select(row => new DimensionHeroPick(Number(row, "rewardHeroSub"),
            Number(row, "pickProb"), Number(row, "rewardType"), Number(row, "rewardValue"))).ToLookup(row => row.Group);
        var farmingConfig = content["FARMING_CONFIG"]!.AsObject();
        var heroPrice = Number(farmingConfig, "FARMING_REWARD_CHANGE_GOLD");
        var heroIncrease = Number(farmingConfig, "FARMING_REWARD_CHANGE_GOLD_ADD");
        var heroAttempts = Number(farmingConfig, "FARMING_HERO_DAILY_GET_COUNT");
        var hiddenTicket = Number(farmingConfig, "HIDDEN_TICKET_ITEMID");
        var hiddenDraws = content["dimensionHiddenDraws"]!.Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        var episodes = Rows("DYNAMIC_EPISODE").Select(row => new DynamicEpisode(Number(row, "episodeId"),
            Number(row, "chapterId"), Number(row, "storyId"), Number(row, "stageId"), Number(row, "rewardGroupId"),
            Number(row, "unlockEpisode_1"), Number(row, "unlockEpisode_2"), Number(row, "teamId"),
            Number(row, "episodeType")))
            .ToDictionary(row => row.Id);
        var episodeRewards = Rows("DYNAMIC_REWARD").Where(row => Number(row, "type") == 1)
            .ToLookup(row => Number(row, "rewardGroup"), row => Reward(row));
        var firstClear = Rows("STAGE_FIRST_CLEAR_REWARD").ToLookup(row => Number(row, "stageId"), row => Reward(row, "qty"));
        var scores = content["STAGE_CLEAR_REWARD"]!.AsObject().ToDictionary(pair => int.Parse(pair.Key),
            pair => new WarStageScore((int)pair.Value!["attainmentScore"]!, (int)pair.Value["rewardPick"]!));
        var achievements = Rows("ACHIEVEMENTS").ToDictionary(row => Number(row, "id"));
        var slots = Rows("DISPATCH_SLOT").Select(row => new DispatchSlot(Number(row, "chapter"),
            Number(row, "slotNum"), Number(row, "requireClearStage"))).ToDictionary(row => (row.Chapter, row.Slot));
        var objectives = Rows("DISPATCH_ACHIEVEMENT").ToLookup(row => Number(row, "stageId"), row =>
        {
            var id = Number(row, "achieveId");
            var definition = achievements[id];
            return new DispatchObjective(id, Number(row, "clearRankNum"), Number(definition, "acheieveType"),
                Number(definition, "value1"), Number(definition, "value2"), Number(definition, "complete"));
        });
        var dispatchHeroes = content["DISPATCH_HERO_TRAITS"]!.AsObject().ToDictionary(pair => long.Parse(pair.Key), pair =>
        {
            var traits = pair.Value!.AsArray().Select(value => (int)value!).ToArray();
            return new DispatchHeroTraits(traits[0], traits[1], traits[2], traits[3], traits[4..]);
        });
        var epicChapters = Rows("EPIC_QUEST_SET").Select(row => new EpicChapter(Number(row, "epicQuestGroup"),
            Number(row, "epicHeroId"), Number(row, "openType"), Number(row, "openValue1"),
            Number(row, "openValue2"), Number(row, "deluxeAbility"))).ToDictionary(row => row.Group);
        var epicQuests = Rows("EPIC_QUEST").Select(row =>
        {
            var id = Number(row, "id");
            var definition = achievements[id];
            var rewards = definition["rewards"]!.AsArray().OfType<JsonObject>()
                .Select(reward => new WarReward(Number(reward, "Type"), Number(reward, "value"), Number(reward, "qty")))
                .ToArray();
            return new EpicQuest(id, Number(row, "questGroupId"), Number(definition, "acheieveType"),
                Number(definition, "value1"), Number(definition, "value2"), Number(definition, "complete"),
                Number(definition, "requestId"), rewards.Take(1).ToArray(), rewards.Skip(1).ToArray());
        }).ToDictionary(row => row.Id);
        var research = Rows("EPIC_RESEARCH").ToLookup(row => Number(row, "researchId"), row =>
            new EpicResearch(Number(row, "researchId"), Number(row, "researchGroup"), Number(row, "itemType"),
                Number(row, "itemValue"), Number(row, "itemQty"), Number(row, "researchType"),
                Number(row, "researchCompleteValue"), Number(row, "researchValue1"), Number(row, "researchValue2"),
                Number(row, "skipValue"), Number(row, "skipCash"), Number(row, "skipValue2"), Number(row, "skipCash2")));
        var epicHeroes = content["EPIC_HEROES"]!.AsObject().ToDictionary(pair => int.Parse(pair.Key),
            pair => pair.Value!.AsObject());
        var collectionParts = Rows("EPIC_COLLECTION").ToLookup(row => Number(row, "collectionId"), row =>
            new EpicCollectionPart(Number(row, "partId"), Number(row, "reqQty")));
        var collectionRewards = Rows("EPIC_COLLECTION_REWARD").ToDictionary(row => Number(row, "collectionId"),
            row => Reward(row));
        var partPools = Rows("EPIC_COLLECTION_PROB_PARTS").ToLookup(row => Number(row, "partsGroupId"),
            row => Number(row, "partsId"));
        var collectionSources = Rows("EPIC_COLLECTION_PROB_GET")
            .GroupBy(row => (Number(row, "stageType"), Number(row, "stageChapter")))
            .ToDictionary(group => group.Key, group => group.Select(row => Number(row, "partsGroupId"))
                .Distinct().SelectMany(pool => partPools[pool]).ToArray());
        var dispatchGrowth = Rows("DISPATCH_GROWTH_SCORE").Select(row =>
            new DispatchGrowth(Number(row, "growthScore"), Number(row, "expAddRate"))).OrderBy(x => x.Score).ToArray();
        var dispatchLevels = Rows("DISPATCH_LEVEL").Select(row => new DispatchLevel(Number(row, "dispatchLevel"),
            Number(row, "requireExp"), new(Number(row, "lvRewardType"), Number(row, "lvRewardValue"),
                Number(row, "lvRewardQty")))).ToDictionary(row => row.Level);
        var icons = Rows("SPECIAL_ICON").Select(row => Number(row, "iconId")).ToHashSet();
        var storyBoxRevision = (string?)content["storyBoxProbabilityRevision"];
        var storyBoxDraws = content["storyBoxDraws"]?.Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web);
        if (stages.Count == 0 || dimension.Values.Any(row => !stages.ContainsKey(row.Stage) ||
                !dimensionRewards.Contains(row.RewardGroup)) ||
            heroPicks.Count == 0 || heroPrice <= 0 || heroIncrease < 0 || heroAttempts <= 0 || hiddenTicket <= 0 ||
            dimensionRewards.SelectMany(group => group).Any(row => row.Kind == 2 && !hiddenDraws.ContainsKey(row.RandomPool)) ||
            string.IsNullOrEmpty(storyBoxRevision) || storyBoxDraws is not { Count: > 0 } ||
            storyBoxDraws.Values.Concat(hiddenDraws.Values).Any(pool => pool.Length == 0 ||
                pool.Any(reward => reward.Weight < 0 || reward.Quantity <= 0) ||
                pool.Sum(reward => reward.Weight) != 1_000_000) ||
            heroPicks.Any(group => group.Any(row => row.Weight <= 0) || group.Sum(row => row.Weight) != 1_000_000) ||
            episodes.Values.Any(row => row.Stage != 0 && !stages.ContainsKey(row.Stage) ||
                row.Prerequisite != 0 && !episodes.ContainsKey(row.Prerequisite) ||
                row.SecondPrerequisite != 0 && !episodes.ContainsKey(row.SecondPrerequisite)))
            throw new InvalidDataException("War content contains an unresolved stage or prerequisite.");
        return new(stages, scores, dimension, dimensionRewards, dimensionMissions, heroPicks, heroPrice, heroIncrease,
            heroAttempts, hiddenTicket, hiddenDraws,
            episodes, episodeRewards, firstClear,
            slots, objectives, dispatchHeroes, dispatchGrowth, dispatchLevels, epicChapters, epicQuests, research, epicHeroes,
            collectionParts, collectionRewards, collectionSources, icons, storyBoxDraws);
    }
}
