using System.Globalization;
using System.Text;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Server.Protocol;

internal static class ComicCardRequests
{
    public static ComicCardAction? Parse(string operation, IReadOnlyDictionary<string, string> p) => operation switch
    {
        "UnlockCardDeck" when Int(p.GetValueOrDefault("deckNo"), out var number) => new OpenComicCardDeck(number),
        "EquipCard" or "UnequipCard" when Int(p.GetValueOrDefault("deckNo"), out var deck) &&
            Int(p.GetValueOrDefault("slotNo"), out var slot) && long.TryParse(p.GetValueOrDefault("isn"),
                NumberStyles.None, CultureInfo.InvariantCulture, out var serial) && serial > 0 =>
            new EquipComicCard(serial, deck, slot, operation == "UnequipCard"),
        "SaveCardContents" when Contents(p.GetValueOrDefault("cardContents")) is { } values => new SaveComicCardContents(values),
        "CardBookComplete" when Int(p.GetValueOrDefault("cardBookGroupID"), out var group) => new CompleteComicCardBook(group),
        "CardUpgrade" when Serial(p.GetValueOrDefault("isn"), out var serial) &&
            MaterialSerials(p.GetValueOrDefault("materialISN")) is { } materials => new UpgradeComicCard(serial, materials),
        "CardQuickUpgrade" when Serial(p.GetValueOrDefault("isn"), out var serial) => new UpgradeComicCard(serial, null),
        "CardBatchUpgrade" when Int(p.GetValueOrDefault("grade"), out var grade) => new BatchUpgradeComicCards(grade),
        "ConvertQuality" when Serial(p.GetValueOrDefault("isn"), out var serial) &&
            MaterialSerials(p.GetValueOrDefault("materialISN")) is { Length: 1 } materials => new ConvertComicCardQuality(serial, materials[0]),
        "AwakenCard" when Serial(p.GetValueOrDefault("isn"), out var serial) &&
            MaterialSerials(p.GetValueOrDefault("materialISN")) is { } materials => new AwakenComicCard(serial, materials),
        "ConvertAwakenQuality" when Serial(p.GetValueOrDefault("isn"), out var serial) &&
            Serial(p.GetValueOrDefault("materialISN"), out var material) &&
            FixedSlots(p.GetValueOrDefault("fixOption")) is { } slots => new RerollComicCard(serial, material, slots),
        "UseItem" when Serial(p.GetValueOrDefault("cardIsn"), out var serial) &&
            Serial(p.GetValueOrDefault("isn"), out var ticket) &&
            Int(p.GetValueOrDefault("awakenColor"), out var color) => new ReawakenComicCard(serial, ticket, color),
        _ => null,
    };

    private static string[]? DecodeList(string? encoded)
    {
        if (encoded is null) return null;
        if (encoded.Length == 0) return [];
        try { return Encoding.ASCII.GetString(Convert.FromBase64String(encoded)).Split(','); }
        catch (FormatException) { return null; }
    }

    private static Dictionary<int, int>? Contents(string? encoded)
    {
        if (DecodeList(encoded) is not { Length: > 0 } entries) return null;
        var values = new Dictionary<int, int>();
        foreach (var entry in entries)
        {
            var pair = entry.Split('-');
            if (pair.Length != 2 || !Int(pair[0], out var mode) || !Int(pair[1], out var deck) || !values.TryAdd(mode, deck))
                return null;
        }
        return values;
    }

    private static long[]? MaterialSerials(string? encoded)
    {
        if (DecodeList(encoded) is not { Length: > 0 } entries) return null;
        var values = new long[entries.Length];
        for (var i = 0; i < entries.Length; i++)
            if (!Serial(entries[i], out values[i])) return null;
        return values;
    }

    private static HashSet<int>? FixedSlots(string? encoded)
    {
        if (DecodeList(encoded) is not { } entries) return null;
        var slots = new HashSet<int>();
        foreach (var entry in entries)
            if (!Int(entry, out var slot) || !slots.Add(slot)) return null;
        return slots;
    }

    private static bool Int(string? value, out int result) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result);

    private static bool Serial(string? value, out long result) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result > 0;
}
