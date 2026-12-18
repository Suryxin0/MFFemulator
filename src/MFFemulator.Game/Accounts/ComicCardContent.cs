using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record ComicCardDefinition(int Id, int Grade, int Group, int BaseId, long Sell);
public sealed record ComicCardPrice(long Upgrade, long Convert, long Unequip, int Materials, int Awaken, long RerollGold, int RerollCubes);
public sealed record ComicCardBook(int[] Items);
public sealed record ComicCardConversion(int Grade, bool Premium, long Cost, int ItemId, int Quantity);
public sealed record ComicCardAwakenStage(int Slot, int Quality, int Options);

public sealed record ComicCardContent(int SchemaVersion, string SourceVersion, string BundleSha256,
    int MaxQuality, int MaxGrade, long SecondDeckCost, int CoreItem, Dictionary<int, ComicCardDefinition> Items,
    Dictionary<int, int> Groups, Dictionary<int, int[][]> Qualities, Dictionary<int, int[][]> Options,
    Dictionary<int, ComicCardBook> Books, Dictionary<int, ComicCardPrice> Prices, Dictionary<int, JsonElement[]> Contents,
    ComicCardConversion[] Conversions, Dictionary<int, long> OptionLock,
    Dictionary<int, ComicCardAwakenStage> Awaken, Dictionary<int, int> ReawakenTickets)
{
    public static ComicCardContent Load(string path, ItemIndexContent index)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<ComicCardContent>(gzip, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Card content is empty.");
        var items = index.Items.Where(x => x.ItemType == ComicCardService.ItemType).ToDictionary(x => x.ItemId);
        var outputs = index.Items.Where(x => x.ItemType is 130 or 139).ToDictionary(x => x.ItemId);
        var requiredConversions = data.Items.Values.GroupBy(x => x.Group).SelectMany(group =>
        {
            var premium = group.Any(x => x.Grade > data.MaxGrade);
            return group.Where(x => !premium || x.Grade >= data.MaxGrade).Select(x => (x.Grade, Premium: premium));
        }).ToHashSet();
        if (data.SchemaVersion != 2 || data.SourceVersion != index.ClientVersion || data.BundleSha256.Length != 64 ||
            !data.BundleSha256.All(char.IsAsciiHexDigit) || data.MaxGrade < 1 || data.MaxQuality < 1 ||
            data.SecondDeckCost < 0 || data.Contents.Count == 0 ||
            !data.Items.Keys.ToHashSet().SetEquals(items.Keys) ||
            data.Items.Any(x => x.Key != x.Value.Id || x.Value.Grade < 1 || x.Value.Sell < 0 ||
                items[x.Key].MaxStack != 1 || !data.Prices.ContainsKey(x.Value.Grade) ||
                !data.Groups.ContainsKey(x.Value.Group) || !data.Qualities.ContainsKey(x.Value.BaseId)) ||
            data.Items.Values.GroupBy(x => (x.Group, x.Grade)).Any(x => x.Count() != 1) ||
            data.Qualities.Values.Any(x => x.Length != data.MaxQuality || x.Any(row =>
                row.Length != data.MaxGrade || row.Any(g => !data.Options.ContainsKey(g)))) ||
            data.Options.Values.Any(x => x.Length == 0 || x.Any(row => row.Length != 5 || row[2] < 0 || row[3] < row[2] || row[4] < 0) ||
                x.Sum(row => row[4]) != 10_000) ||
            data.Books.Values.Any(x => x.Items.Length == 0 || x.Items.Distinct().Count() != x.Items.Length ||
                x.Items.Any(i => !data.Items.ContainsKey(i))) ||
            !Enumerable.Range(1, data.MaxQuality).All(data.Prices.ContainsKey) ||
            data.Prices.Values.Any(x => x.Unequip < 0 || x.Upgrade < 0 || x.Convert < 0 || x.Materials < 0 ||
                x.Awaken < 0 || x.RerollGold < 0 || x.RerollCubes < 0) ||
            !data.OptionLock.Keys.ToHashSet().SetEquals(Enumerable.Range(1, data.MaxGrade - 1)) ||
            data.OptionLock.Values.Any(x => x <= 0) ||
            !data.Awaken.Values.Select(x => (x.Slot, x.Quality)).ToHashSet().SetEquals(
                from slot in Enumerable.Range(1, data.MaxGrade) from quality in Enumerable.Range(1, data.MaxQuality)
                select (slot, quality)) ||
            data.Awaken.Any(x => x.Key != 100 * x.Value.Slot + x.Value.Quality || !data.Options.ContainsKey(x.Value.Options)) ||
            !data.ReawakenTickets.Keys.ToHashSet().SetEquals(index.Items.Where(x => x.ItemType == ComicCardService.ReawakenTicketType)
                .Select(x => x.ItemId)) || data.ReawakenTickets.Values.Any(x => x < 1 || x > data.MaxGrade) ||
            !index.Items.Any(x => x.ItemId == data.CoreItem && x.ItemType == 127) ||
            data.Conversions is null || !requiredConversions.SetEquals(data.Conversions.Select(x => (x.Grade, x.Premium))) ||
            data.Conversions.Length != requiredConversions.Count ||
            data.Conversions.Any(x => x.Cost < 0 || x.Quantity <= 0 || !outputs.TryGetValue(x.ItemId, out var result) ||
                result.ItemType != (x.Premium ? 139 : 130) || result.MaxStack < 1))
            throw new InvalidDataException("Card state rules do not match the target content index.");
        return data;
    }

    // Fixture materializer only: quality is an explicit test state, not an
    // invented quality RNG or a production card acquisition path.
    public string FixtureOptions(int itemId, int quality)
    {
        var card = Items[itemId];
        var groups = Qualities[card.BaseId][quality - 1].Take(Math.Min(card.Grade, MaxGrade));
        return string.Join(',', groups.Select(group =>
        {
            var selected = Options[group].First(x => x[4] > 0);
            return EncodeOption(group, selected, selected[2]);
        }));
    }

    internal static string EncodeOption(int group, int[] option, int value) =>
        option[1] > 0 ? FormattableString.Invariant($"{group}-0-0") :
            FormattableString.Invariant($"{group}-{option[0]}-{value}");
}
