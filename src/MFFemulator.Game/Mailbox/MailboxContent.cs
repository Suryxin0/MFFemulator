using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record WeightedMailReward(int Weight, MailReward Reward);
public sealed record MailboxContent(int SchemaVersion, string BundleSha256, Dictionary<int, MailReward[]> Selectors,
    Dictionary<int, WeightedMailReward[]> LocalRandom)
{
    public IReadOnlyDictionary<int, Dictionary<int, CraftingHeroChoice>> HeroSelectors { get; init; } =
        new Dictionary<int, Dictionary<int, CraftingHeroChoice>>();
    public IReadOnlyDictionary<int, Dictionary<int, CraftingHeroChoice>> PackageHeroes { get; init; } =
        new Dictionary<int, Dictionary<int, CraftingHeroChoice>>();
    public IReadOnlyDictionary<int, Dictionary<int, CraftingHeroChoice>> HeroRandomRewards { get; init; } =
        new Dictionary<int, Dictionary<int, CraftingHeroChoice>>();

    public static MailboxContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<MailboxContent>(zip, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Mailbox selector catalog is empty.");
        var itemIds = items.Items.Select(item => item.ItemId).ToHashSet();
        if (data.SchemaVersion != 2 || !string.Equals(data.BundleSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            data.Selectors.Values.Any(x => x.Length == 0 || x.Any(y => y.Quantity <= 0)) ||
            data.LocalRandom.Values.Any(x => x.Any(y => y.Weight < 0 || y.Reward.Quantity <= 0) || x.Sum(y => y.Weight) != 1_000_000) ||
            data.HeroSelectors.Any(pool => !data.Selectors.TryGetValue(pool.Key, out var choices) ||
                choices.Length != pool.Value.Count || choices.Any(choice => choice.Type != 200 ||
                    choice.Quantity != 1 || !pool.Value.ContainsKey(choice.Value))) ||
            data.HeroSelectors.Values.Concat(data.PackageHeroes.Values).Concat(data.HeroRandomRewards.Values)
                .Any(pool => pool.Count == 0 || pool.Values.Any(row => row.Refund <= 0 ||
                    !itemIds.Contains(row.Fragment) || row.Potential is < 0)))
            throw new InvalidDataException("Mailbox selector catalog does not match the active content.");
        return data;
    }
}
