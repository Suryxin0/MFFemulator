using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record CraftingContent(string SourceVersion, string BundleSha256, string ProbabilityRevision,
    string ExchangeOddsSha256, int MachineId, int UnlockStage, int EventCategory, IReadOnlyDictionary<int, CraftingLevel> Levels,
    IReadOnlyDictionary<int, CraftingRecipe> Recipes, IReadOnlyDictionary<int, IReadOnlyList<CraftingCandidate>> Pools,
    IReadOnlyDictionary<int, IReadOnlyDictionary<int, CraftingHeroChoice>> HeroChoices)
{
    public static CraftingContent Load(string path, ItemIndexContent inventory)
    {
        var data = JsonSerializer.Deserialize<CraftingContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (data is null || data.SourceVersion != inventory.ClientVersion || data.BundleSha256 != inventory.Source.BundleSha256 ||
            data.ExchangeOddsSha256.Length != 64 || data.Levels.Count == 0 || data.Recipes.Count == 0)
            throw new InvalidDataException("Crafting content does not match the local item catalog.");
        return data;
    }
}

public sealed record CraftingLevel(int ReqShieldLevel, long ReqGold, int JackpotBonus,
    IReadOnlyList<CraftingUpgradeMaterial> Materials);
public sealed record CraftingUpgradeMaterial(int ItemId, int Quantity);
public sealed record CraftingCandidate(int ItemId, int Quantity, int Weight);
public sealed record CraftingHeroChoice(int Fragment, int Refund, int? Potential = null);
public sealed record CraftingMaterial(int Slot, IReadOnlyList<int> ItemIds, int Quantity, bool NeedsSelection);
public sealed record CraftingRecipe(int ExchangeId, int CategoryId, int Group, int UnlockLevel, int UnlockType,
    int UnlockValue, int ResetType, int LimitCount, int LimitCountCash, int SetCountYn, long CostGold, long CostCash,
    int RewardType, int RewardValue, int RewardQty, int JackpotRewardType, int JackpotRewardValue, int JackpotRewardQty,
    int JackpotProb, int SuccProb, IReadOnlyDictionary<int, IReadOnlyList<CraftingMaterial>> Materials);
