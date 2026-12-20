using System.Text.Json;

namespace MFFemulator.Game.Characters;

public sealed record HeroAddonContent(string SourceVersion, string BundleSha256, int RequiredTier,
    int PointLimit, int StatResetPrice, int SkillResetPrice, IReadOnlyDictionary<int, HeroAddonGroup> Groups,
    IReadOnlyDictionary<int, HeroAddonLevel> Levels, IReadOnlyDictionary<int, int> Stats,
    IReadOnlyDictionary<int, int[]> SkillGroups, IReadOnlyDictionary<int, int> SkillCaps)
{
    public static HeroAddonContent Load(string path) => JsonSerializer.Deserialize<HeroAddonContent>(
        File.ReadAllText(path), JsonSerializerOptions.Web) ?? throw new InvalidDataException("Elite gear content is empty.");
}

public sealed record HeroAddonGroup(int SkillGroup, HeroAddonPrice Price);
public sealed record HeroAddonPrice(int Coin, EquipmentMaterial[] Materials);
public sealed record HeroAddonLevel(HeroAddonPrice Price, int StatPoints, int SkillPoints,
    HeroAddonOutcome[] Outcomes);
public sealed record HeroAddonOutcome(int SuccessType, int Weight, int Points);
