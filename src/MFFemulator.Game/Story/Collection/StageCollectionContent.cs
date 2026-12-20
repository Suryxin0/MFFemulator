using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record StageCollectionPiece(int CollectionId, int CollectionGroupId, int CollectionQty, int Point)
{
    public int Weight { get; init; } = WeightedRewardChoice.UniformWeight;
}
public sealed record StageCollectionLink(int CollectionId, int ObtainType, int ObtainValue, int StageType);
public sealed record StageCollectionReward(int RewardId, int CollectionGroupId, int Point,
    int RewardType, int RewardValue, int RewardQty, int AbilityId, int AbilityValue);
public sealed record StageCollectionRecipe(int CollectionId, int Material, int Qty, int MaterialGroup);
public sealed record ArchiveToken(int CountryType, int CollectionId, int GroupId, int ItemId);
public sealed record ArchiveTokenReward(int CountryType, int GroupId, int RewardType, int RewardValue, int RewardQty);

public sealed record StageCollectionContent(IReadOnlyDictionary<int, StageCollectionPiece> Pieces,
    ILookup<int, int> StageDrops, ILookup<int, int> TypeDrops, IReadOnlyDictionary<int, StageCollectionReward> Rewards,
    ILookup<int, StageCollectionRecipe> Recipes, IReadOnlyDictionary<int, ItemDefinition> Materials,
    ILookup<int, ArchiveToken> Tokens, IReadOnlyDictionary<int, ArchiveTokenReward> TokenRewards,
    IReadOnlySet<int>? WarDropStages = null)
{
    private const int GlobalTokenCountry = 0;
    public int DropPercent { get; init; } = 10;

    public static StageCollectionContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var source = new GZipStream(file, CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<Export>(source, JsonSerializerOptions.Web) ??
            throw new InvalidDataException("Stage collection content is empty.");
        var pieces = data.Pieces.ToDictionary(row => row.CollectionId);
        var groups = data.Pieces.Select(row => row.CollectionGroupId).ToHashSet();
        var itemIds = data.Recipes.Select(row => row.Material).ToHashSet();
        var itemDefinitions = items.Items.ToDictionary(row => row.ItemId);
        var materials = itemDefinitions.Where(row => itemIds.Contains(row.Key)).ToDictionary();
        var tokenRewards = data.TokenRewards.ToDictionary(row => row.GroupId);
        if (data.SchemaVersion != 3 || data.SourceVersion != items.ClientVersion ||
            !string.Equals(data.BundleSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            pieces.Count == 0 || data.Links.Length == 0 || data.Rewards.Length == 0 ||
            data.LocalDropStageTypes.Length == 0 ||
            data.LocalDropStages is not { Length: > 0 } ||
            pieces.Values.Any(row => row.CollectionQty <= 0 || row.Point <= 0) ||
            data.Links.Any(row => row.ObtainType is not (1 or 2) || row.ObtainValue <= 0 || row.StageType <= 0 ||
                (row.ObtainType == 2 && row.ObtainValue != row.StageType) || !pieces.ContainsKey(row.CollectionId)) ||
            data.Rewards.Any(row => !groups.Contains(row.CollectionGroupId) || row.Point <= 0 ||
                (row.RewardType > 0 ? row.RewardQty <= 0 : row.AbilityId <= 0)) ||
            data.Recipes.Any(row => row.Qty <= 0 || !pieces.ContainsKey(row.CollectionId) || !materials.ContainsKey(row.Material)) ||
            data.Tokens.Length == 0 || data.Tokens.Select(row => (row.CountryType, row.CollectionId)).Distinct().Count() != data.Tokens.Length ||
            data.Tokens.Any(row => itemDefinitions.GetValueOrDefault(row.ItemId)?.ItemType != EventTokenArchiveService.TokenItemType ||
                !tokenRewards.TryGetValue(row.GroupId, out var group) || group.CountryType != row.CountryType) ||
            tokenRewards.Values.Any(row => row.RewardType != 0 && (row.RewardType != 100 || row.RewardQty <= 0 ||
                itemDefinitions.GetValueOrDefault(row.RewardValue)?.ItemType != SpecialIconService.ItemType)))
            throw new InvalidDataException($"{path}: stage collection definitions differ from the active content.");
        var localDropStages = data.LocalDropStageTypes.ToHashSet();
        var approvedStages = data.LocalDropStages.ToHashSet();
        var dropLinks = data.Links.Where(row => localDropStages.Contains(row.StageType) ||
            row.ObtainType == 1 && approvedStages.Contains(row.ObtainValue)).Distinct().ToArray();
        var globalTokens = data.Tokens.Where(row => row.CountryType == GlobalTokenCountry).ToLookup(row => row.GroupId);
        var globalTokenRewards = tokenRewards.Values.Where(row => row.CountryType == GlobalTokenCountry).ToDictionary(row => row.GroupId);
        return new(pieces, dropLinks.Where(row => row.ObtainType == 1).ToLookup(row => row.ObtainValue, row => row.CollectionId),
            dropLinks.Where(row => row.ObtainType == 2).ToLookup(row => row.ObtainValue, row => row.CollectionId),
            data.Rewards.ToDictionary(row => row.RewardId), data.Recipes.ToLookup(row => row.CollectionId), materials,
            globalTokens, globalTokenRewards, approvedStages);
    }

    private sealed record Export(int SchemaVersion, string SourceVersion, string BundleSha256,
        StageCollectionPiece[] Pieces, StageCollectionLink[] Links, StageCollectionReward[] Rewards,
        StageCollectionRecipe[] Recipes, int[] LocalDropStageTypes, int[] LocalDropStages,
        ArchiveToken[] Tokens, ArchiveTokenReward[] TokenRewards);
}
