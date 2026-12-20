using System.Text.Json;
using System.Text.Json.Nodes;

namespace MFFemulator.Game.Characters;

public sealed record HeroGrowthContent(
    IReadOnlyDictionary<int, HeroSummonRule> Summons,
    IReadOnlyDictionary<string, HeroMasteryRule> Masteries,
    IReadOnlyDictionary<long, HeroRankRule> Ranks,
    IReadOnlyDictionary<int, long> Thresholds,
    IReadOnlyDictionary<int, long> Chips,
    IReadOnlyDictionary<int, HeroEquipmentRule> AutomaticEquipment,
    IReadOnlyDictionary<int, IReadOnlyList<HeroOptionRule>> Options,
    IReadOnlyDictionary<string, long> AgentGrowth,
    IReadOnlyList<AgentLevelRule> AgentLevels,
    JsonObject AgentTemplate)
{
    public string? SourceVersion { get; init; }
    public string? BundleSha256 { get; init; }

    public static HeroGrowthContent Load(string path) => JsonSerializer.Deserialize<HeroGrowthContent>(
        File.ReadAllText(path), JsonSerializerOptions.Web) ?? throw new InvalidDataException("Hero growth content is empty.");
}

public sealed record HeroSummonRule(JsonObject Hero, int MaterialId, int MaterialType, int Quantity, int NativeTier = 1,
    int RefundQuantity = 0);
public sealed record HeroMasteryRule(long CoinCost, int MapId, int MapQuantity, int MaterialId, int MaterialType, int MaterialQuantity);
public sealed record HeroRankRule(long HeroId, int HeroGroupId, int UniformId, int Tier, int Grade,
    int MaximumLevel, int MapId, int MapQuantity, long CoinCost, IReadOnlyList<int> SkillIds);
public sealed record HeroEquipmentRule(int Id, int HeroGroupId, int Slot, int Rank, int RequiredLevel, int OptionGroup);
public sealed record HeroOptionRule(int Type, int Minimum, int Maximum, int Probability);
public sealed record AgentLevelRule(int Level, long MaximumExp);
