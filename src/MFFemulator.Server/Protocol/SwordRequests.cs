using System.Globalization;
using System.Text;
using MFFemulator.Game.Characters;

namespace MFFemulator.Server.Protocol;

internal static class SwordRequests
{
    public static SwordAction? Parse(string operation, IReadOnlyDictionary<string, string> p) => operation switch
    {
        "EnchantSword" when Serial(p, "isn", out var sword) && Serial(p, "materialISN", out var rune) =>
            new EnchantSword(sword, rune),
        "BatchEnchantSword" when Int(p.GetValueOrDefault("enchantLevel"), out var level) &&
            Int(p.GetValueOrDefault("enchantCount"), out var count) && Serial(p, "materialISN", out var rune) &&
            p.GetValueOrDefault("isAutoDisassemble") is "0" or "1" && Purity(p.GetValueOrDefault("filterList")) is { } purity =>
            new BatchEnchantSwords(level, count, rune, purity, p["isAutoDisassemble"] == "1"),
        "EnchantSwordUndo" when Serial(p, "isn", out var sword) && Serial(p, "materialIsn", out var ticket) =>
            new UndoSword(sword, ticket),
        "ConvertSpecialSword" when Serial(p, "isn", out var sword) => new ConvertSword(sword),
        "BatchConvertSpecialSword" when Int(p.GetValueOrDefault("convertCount"), out var count) => new BatchConvertSwords(count),
        "ChangeSwordOption" when Serial(p, "isn", out var sword) && Serial(p, "materialISN", out var material) &&
            Slots(p.GetValueOrDefault("optionChangeLock")) is { } fixedSlots => new RerollSword(sword, material, fixedSlots),
        "EquipSword" or "UnequipSword" when Serial(p, "isn", out var sword) && Int(p.GetValueOrDefault("slotNo"), out var slot) =>
            new MountSword(sword, slot, operation == "UnequipSword"),
        "DisassembleSword" when Serials(p.GetValueOrDefault("items")) is { } swords => new DisassembleSwords(swords),
        _ => null,
    };

    private static int[]? Purity(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return [];
        var pieces = raw.Split(',');
        var values = new int[pieces.Length];
        for (var i = 0; i < pieces.Length; i++)
            if (!Int(pieces[i], out values[i]) || values[i] > 7) return null;
        return values;
    }

    private static HashSet<int>? Slots(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return [];
        if (Decode(raw) is not { } entries) return null;
        var slots = new HashSet<int>();
        foreach (var entry in entries)
            if (!Int(entry, out var slot) || !slots.Add(slot)) return null;
        return slots;
    }

    private static long[]? Serials(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || Decode(raw) is not { } entries) return null;
        var values = new long[entries.Length];
        for (var i = 0; i < entries.Length; i++)
            if (!long.TryParse(entries[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]) || values[i] <= 0) return null;
        return values;
    }

    private static string[]? Decode(string raw)
    {
        try { return Encoding.ASCII.GetString(Convert.FromBase64String(raw)).Split(','); }
        catch (FormatException) { return null; }
    }

    private static bool Int(string? text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static bool Serial(IReadOnlyDictionary<string, string> p, string field, out long value) =>
        long.TryParse(p.GetValueOrDefault(field), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
}
