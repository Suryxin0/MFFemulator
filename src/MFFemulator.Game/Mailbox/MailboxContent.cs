using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record WeightedMailReward(int Weight, MailReward Reward);
public sealed record MailboxContent(int SchemaVersion, string BundleSha256, Dictionary<int, MailReward[]> Selectors,
    Dictionary<int, WeightedMailReward[]> LocalRandom)
{
    public static MailboxContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<MailboxContent>(zip, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Mailbox selector catalog is empty.");
        if (data.SchemaVersion != 1 || !string.Equals(data.BundleSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            data.Selectors.Values.Any(x => x.Length == 0 || x.Any(y => y.Quantity <= 0)) ||
            data.LocalRandom.Values.Any(x => x.Any(y => y.Weight < 0 || y.Reward.Quantity <= 0) || x.Sum(y => y.Weight) != 1_000_000))
            throw new InvalidDataException("Mailbox selector catalog does not match the active content.");
        return data;
    }
}
