using System.Text.Json;

namespace MFFemulator.Game.Characters;

public sealed record HeroClosureContent(string SourceVersion, string BundleSha256, int AwakeningLevel, int AwakeSkillCap,
    IReadOnlyDictionary<long, HeroAwakeningPath> AwakeningPaths,
    IReadOnlyDictionary<string, HigherTierRule> AwakeningPrices,
    IReadOnlyDictionary<int, HigherTierRule> AwakenedSkillPrices,
    IReadOnlyDictionary<long, HeroRankRule> NativeRanks,
    IReadOnlyDictionary<string, HeroMasteryRule> NativeMasteries,
    IReadOnlyDictionary<int, HeroEquipmentRule> NativeAutomaticEquipment,
    IReadOnlyDictionary<long, long> NativeFragmentExperience,
    IReadOnlyDictionary<string, long> NativeMaterials,
    IReadOnlyDictionary<int, int> ItemTypes)
{
    public static HeroClosureContent Load(string path, HigherGrowthContent higher)
    {
        var result = JsonSerializer.Deserialize<HeroClosureContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (result is null || result.SourceVersion != higher.SourceVersion || result.BundleSha256 != higher.BundleSha256)
            throw new InvalidDataException("Awakening/native growth data does not match the current hero tables.");
        return result;
    }
}
public sealed record HeroAwakeningPath(long Target, int Skill);
