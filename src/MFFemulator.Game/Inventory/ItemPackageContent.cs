using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Inventory;

public sealed record BoxRecoveryDelivery(int MailSource, bool DeliverContents = false);

public sealed record ItemPackageContent(string SourceVersion, string BundleSha256, string ProbabilityRevision,
    IReadOnlyDictionary<int, ShopReward[]> Packages, IReadOnlyDictionary<int, ShopReward[]> Draws,
    IReadOnlyDictionary<int, Dictionary<int, CraftingHeroChoice>> ShopHeroChoices,
    IReadOnlyDictionary<int, ShopReward[]> HeroMailDraws)
{
    // These pools share an ITEM ID but cannot be opened from inventory.
    public IReadOnlyDictionary<int, BoxRecoveryDelivery> NonInventoryDraws { get; init; } =
        new Dictionary<int, BoxRecoveryDelivery>();

    public static ItemPackageContent Load(string path, ItemIndexContent inventory)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var result = JsonSerializer.Deserialize<ItemPackageContent>(gzip, JsonSerializerOptions.Web);
        if (result is null || result.SourceVersion != inventory.ClientVersion ||
            result.BundleSha256 != inventory.Source.BundleSha256 || result.Packages.Count == 0 ||
            result.Draws.Values.Concat(result.HeroMailDraws.Values).Any(pool =>
                pool.Length == 0 || pool.Any(r => r.Weight < 0 || r.Quantity <= 0) || pool.Sum(r => r.Weight) != 1_000_000) ||
            result.HeroMailDraws.Any(pool => !result.ShopHeroChoices.TryGetValue(pool.Key, out var choices) ||
                pool.Value.Any(r => r.Type != 200 || r.Quantity != 1) ||
                pool.Value.Length != choices.Count || !choices.Keys.ToHashSet().SetEquals(pool.Value.Select(x => x.Value))))
            throw new InvalidDataException("Item-package data does not match the target item index.");
        return result;
    }

    public static bool IsContainer(int type) => type == 300 || type is >= 400 and <= 403;
}
