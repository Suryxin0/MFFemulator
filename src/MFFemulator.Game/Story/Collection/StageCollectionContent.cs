using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record StageCollectionPiece(int CollectionId, int CollectionGroupId, int CollectionQty, int Point);
public sealed record StageCollectionLink(int CollectionId, int ObtainType, int ObtainValue);
public sealed record StageCollectionReward(int RewardId, int CollectionGroupId, int Point,
    int RewardType, int RewardValue, int RewardQty, int AbilityId, int AbilityValue);
public sealed record StageCollectionRecipe(int CollectionId, int Material, int Qty, int MaterialGroup);

public sealed record StageCollectionContent(IReadOnlyDictionary<int, StageCollectionPiece> Pieces,
    ILookup<int, int> StageDrops, ILookup<int, int> TypeDrops, IReadOnlyDictionary<int, StageCollectionReward> Rewards,
    ILookup<int, StageCollectionRecipe> Recipes, IReadOnlyDictionary<int, ItemDefinition> Materials)
{
    public static StageCollectionContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var source = new GZipStream(file, CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<Export>(source, JsonSerializerOptions.Web) ??
            throw new InvalidDataException("Stage collection content is empty.");
        var pieces = data.Pieces.ToDictionary(row => row.CollectionId);
        var groups = data.Pieces.Select(row => row.CollectionGroupId).ToHashSet();
        var itemIds = data.Recipes.Select(row => row.Material).ToHashSet();
        var materials = items.Items.Where(row => itemIds.Contains(row.ItemId)).ToDictionary(row => row.ItemId);
        if (data.SchemaVersion != 1 || data.SourceVersion != items.ClientVersion ||
            !string.Equals(data.BundleSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            pieces.Count == 0 || data.Links.Length == 0 || data.Rewards.Length == 0 ||
            pieces.Values.Any(row => row.CollectionQty <= 0 || row.Point <= 0) ||
            data.Links.Any(row => row.ObtainType is not (1 or 2) || row.ObtainValue <= 0 || !pieces.ContainsKey(row.CollectionId)) ||
            data.Rewards.Any(row => !groups.Contains(row.CollectionGroupId) || row.Point <= 0 ||
                (row.RewardType > 0 ? row.RewardQty <= 0 : row.AbilityId <= 0)) ||
            data.Recipes.Any(row => row.Qty <= 0 || !pieces.ContainsKey(row.CollectionId) || !materials.ContainsKey(row.Material)))
            throw new InvalidDataException($"{path}: stage collection definitions differ from the active content.");
        return new(pieces, data.Links.Where(row => row.ObtainType == 1).ToLookup(row => row.ObtainValue, row => row.CollectionId),
            data.Links.Where(row => row.ObtainType == 2).ToLookup(row => row.ObtainValue, row => row.CollectionId),
            data.Rewards.ToDictionary(row => row.RewardId), data.Recipes.ToLookup(row => row.CollectionId), materials);
    }

    private sealed record Export(int SchemaVersion, string SourceVersion, string BundleSha256,
        StageCollectionPiece[] Pieces, StageCollectionLink[] Links, StageCollectionReward[] Rewards, StageCollectionRecipe[] Recipes);
}
