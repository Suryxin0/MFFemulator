using System.Text.Json;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record SquadContent(string SourceVersion, string BundleSha256, int CommonToken, int ChangeCrystals,
    IReadOnlyDictionary<int, SquadGroup> Groups)
{
    public static SquadContent Load(string path, HigherGrowthContent heroes, ItemIndexContent inventory)
    {
        var content = JsonSerializer.Deserialize<SquadContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (content is null || content.SourceVersion != heroes.SourceVersion || content.BundleSha256 != heroes.BundleSha256 ||
            content.SourceVersion != inventory.ClientVersion || content.BundleSha256 != inventory.Source.BundleSha256 ||
            content.Groups.Count == 0)
            throw new InvalidDataException("Squad content does not match the local hero and item catalog.");
        return content;
    }
}

public sealed record SquadGroup(int Token, int GoodsId, IReadOnlyList<SquadAchievementRule> Achievements,
    IReadOnlyDictionary<int, SquadSpecialLevel> Special);
public sealed record SquadAchievementRule(int AchievementId, int Level, int ConditionType, int Threshold, int RequiredCount,
    IReadOnlyList<int> Members, int Tokens, IReadOnlyDictionary<int, IReadOnlyList<SquadOptionRule>> Options);
public sealed record SquadOptionRule(int SkillId, int SquadOptionLevel, int LvupPrice, int LvupRewardQty);
public sealed record SquadSpecialLevel(int SkillId, int LvupPrice, int SuccessProb);
