using System.Text.Json;

namespace MFFemulator.Game.Characters;

public sealed record HigherGrowthContent(string SourceVersion, string BundleSha256,
    IReadOnlyList<int> PotentialLimits, IReadOnlyDictionary<string, int> Constants,
    IReadOnlyDictionary<long, HigherHero> Heroes, IReadOnlyDictionary<string, HigherTierRule> Tiers,
    IReadOnlyDictionary<string, PotentialRule> Potentials, IReadOnlyDictionary<string, long> Thresholds,
    IReadOnlyDictionary<string, long> LevelMaterials, IReadOnlyDictionary<int, int> Fragments)
{
    public static HigherGrowthContent Load(string path) => JsonSerializer.Deserialize<HigherGrowthContent>(
        File.ReadAllText(path), JsonSerializerOptions.Web) ?? throw new InvalidDataException("Higher growth content is empty.");
}

public sealed record HigherHero(long Id, int Group, int Tier, int Grade, int Uniform, bool Visible,
    int GrowType, int Status, int MaximumLevel, long Next, int NextTier, int PotentialAwaken,
    IReadOnlyList<int> Skills);
public sealed record HigherTierRule(long Coin, IReadOnlyList<EquipmentMaterial> Materials);
public sealed record PotentialRule(int Band, int Grade, int SearchPoints, int RequiredLevel,
    int MaximumLevel, int SuccessPoints, long CoinPerPercent, long FragmentExp,
    long OwnFragmentExp, IReadOnlyList<PotentialMaterial> Materials);
public sealed record PotentialMaterial(int Id, int Type, int Points);
