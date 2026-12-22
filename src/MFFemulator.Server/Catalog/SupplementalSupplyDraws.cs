using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Server.Catalog;

internal static class SupplementalSupplyDraws
{
    internal static (IReadOnlyDictionary<int, ShopReward[]> Draws, IReadOnlySet<int> EqualPoolIds) Load(
        string path, ItemIndexContent index, string probabilityRevision, IReadOnlySet<int> iconItems,
        IEnumerable<int> ownedPools, MailboxContent mailbox, EmblemContent emblems, JarvisContent jarvis)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<Export>(gzip, JsonSerializerOptions.Web);
        var knownPools = index.Items.Where(item => item.ItemType == 300).Select(item => item.UseValue).ToHashSet();
        var knownItems = index.Items.ToDictionary(item => item.ItemId);
        if (data is null || data.FormatRevision is not (2 or 3) || data.SourceVersion != index.ClientVersion ||
            data.BundleSha256 != index.Source.BundleSha256 || data.ProbabilityRevision != probabilityRevision ||
            data.ProbabilitySha256.Length != 64 || !data.ProbabilitySha256.All(char.IsAsciiHexDigit) ||
            data.Draws.Any(pair => !knownPools.Contains(pair.Key) || !Valid(pair.Value)))
            throw new InvalidDataException($"{path}: supply odds do not match the target content.");
        var reserved = ownedPools.ToHashSet();
        var supported = data.Draws.Where(pair => !reserved.Contains(pair.Key) &&
            pair.Value.Rows.All(row => Supports(pair.Key, row))).ToArray();
        return (supported.ToDictionary(pair => pair.Key, pair => pair.Value.Rows),
            supported.Where(pair => pair.Value.WeightSource == "local-equal").Select(pair => pair.Key).ToHashSet());

        bool Supports(int pool, ShopReward row) => row.Type switch
        {
            100 => RewardInventory.SupportsOrdinaryItem(knownItems[row.Value], iconItems) ||
                   emblems.Emblems.ContainsKey(row.Value) || jarvis.Chips.ContainsKey(row.Value),
            200 => mailbox.HeroRandomRewards.GetValueOrDefault(pool)?.ContainsKey(row.Value) == true,
            _ => true,
        };

        bool Valid(Draw draw)
        {
            var rows = draw.Rows;
            if (draw.WeightSource is not ("public" or "local-equal") || rows.Length == 0 ||
                rows.Sum(row => (long)row.Weight) != 1_000_000 ||
                rows.DistinctBy(row => (row.Type, row.Value, row.Quantity)).Count() != rows.Length ||
                rows.Any(row => row.Weight < 0 || row.Quantity <= 0 || !(row.Type == 100 && knownItems.ContainsKey(row.Value) ||
                    data!.FormatRevision == 3 && row.Type == 200 && row.Value > 0 && row.Quantity == 1 ||
                    (row.Value == 0 || data!.FormatRevision == 3 && row.Value > 0) &&
                    (CurrencyChanges.RewardResource(row.Type) is not null || row.Type == 6))))
                return false;
            if (draw.WeightSource == "public") return true;
            var (weight, remainder) = Math.DivRem(1_000_000, rows.Length);
            return rows.Index().All(pair => pair.Item.Weight == weight + (pair.Index < remainder ? 1 : 0));
        }
    }

    private sealed record Export(int FormatRevision, string SourceVersion, string BundleSha256,
        string ProbabilityRevision, string ProbabilitySha256, Dictionary<int, Draw> Draws);
    private sealed record Draw(string WeightSource, ShopReward[] Rows);
}
