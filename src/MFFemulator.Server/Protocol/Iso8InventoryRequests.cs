using System.Globalization;
using System.Text;
using MFFemulator.Game.Characters;

namespace MFFemulator.Server.Protocol;

internal static class Iso8InventoryRequests
{
    public static Iso8InventoryAction? Parse(string operation, IReadOnlyDictionary<string, string> parameters)
    {
        if (operation == "ItemLockAndUnLock")
            return Positive(parameters.GetValueOrDefault("isn"), out var isn)
                && parameters.GetValueOrDefault("ltype") is "0" or "1"
                ? new SetIso8Lock(isn, parameters["ltype"] == "1") : null;

        var field = operation == "SellSeveralItems" ? "isnList" : "materialISN";
        if (!parameters.TryGetValue(field, out var encoded)) return null;
        // These shared item operations have a Base64 list, unlike CombineISO8.
        string decoded;
        try { decoded = Encoding.ASCII.GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return null; }
        var selection = new Dictionary<long, long>();
        foreach (var entry in decoded.Split(','))
        {
            if (operation == "SellSeveralItems")
            {
                var pair = entry.Split(':');
                if (pair.Length != 2 || !Positive(pair[0], out var serial) || !Positive(pair[1], out var count)
                    || !selection.TryAdd(serial, count)) return null;
            }
            else if (!Positive(entry, out var serial) || !selection.TryAdd(serial, 1)) return null;
        }
        return operation == "SellSeveralItems" ? new SellIso8(selection) : new ConvertIso8(selection.Keys.ToArray());
    }

    private static bool Positive(string? text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
}
