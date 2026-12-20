using System.Text.Json;
using System.Text.Json.Nodes;

namespace MFFemulator.Game.Story;

public sealed record StoryContent(JsonObject Info, IReadOnlyList<StoryStage> Stages, JsonObject? FinishInfo = null,
    IReadOnlyDictionary<int, int>? ThemeUnlockStages = null)
{
    public string? SourceVersion { get; init; }
    public string? BundleSha256 { get; init; }

    public static StoryContent Load(string path) =>
        JsonSerializer.Deserialize<StoryContent>(File.ReadAllText(path), JsonSerializerOptions.Web)
        ?? throw new InvalidDataException("Story content is empty.");
}

public sealed record StoryStage(int StageId, int NextStageId, int ThemeId, int EnergyCost,
    int HeroExp, int HeroExpFirst, IReadOnlyList<StoryReward> FirstRewards, IReadOnlyList<StoryReward> ClearRewards,
    bool IsUltimate = false, IReadOnlyList<int>? RequiredClearStages = null, int Chapter = 0);

public sealed record StoryReward(int Type, int Value, int MinQuantity, int MaxQuantity,
    int Probability, int ItemType, int MaxStack);
