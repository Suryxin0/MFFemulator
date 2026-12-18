using System.Globalization;
using System.Text;
using MFFemulator.Game.Characters;

namespace MFFemulator.Server.Protocol;

internal static class SpecialEquipmentRequests
{
    public static SpecialEquipmentAction? Parse(string operation, IReadOnlyDictionary<string, string> p) => operation switch
    {
        "UseItem" when N(p, "itemType", out var type) => UseItem(p, type),
        "UnequipSpecialEquipment" when N(p, "heroGroupID", out var hero) && N(p, "equipType", out var slot)
            => new UnequipSpecialGear(hero, slot),
        "UnlockSpecialEquipmentSlot" when N(p, "heroGroupID", out var hero) && p.GetValueOrDefault("openSlotNo") == "2"
            => new OpenSpecialGearSlot(hero),
        "SaveSpecialEquipmentContentsInfo" when N(p, "heroGroupID", out var hero) && Contents(p) is { } contents
            => new SaveSpecialGearContents(hero, contents),
        "EnchantSpecialEquipment" when Target(p) is { } target && MaterialAmounts(p) is { } amounts
            => new EnhanceSpecialGear(target, amounts),
        "ChangeSpecialEquipmentOption" when Target(p) is { } target && MaterialIds(p) is { Length: 1 } ids
            => new RerollSpecialGear(target, ids[0]),
        "AwakenSpecialEquipment" when Target(p) is { } target && MaterialIds(p) is { } ids &&
            p.GetValueOrDefault("reAwaken") is "0" or "1"
            => new AwakenSpecialGear(target, p["reAwaken"] == "1", ids),
        _ => null,
    };

    private static SpecialEquipmentAction? UseItem(IReadOnlyDictionary<string, string> p, int type)
    {
        if (type == SpecialEquipmentService.InventoryType && L(p, "isn", out var serial) && serial > 0 &&
            N(p, "heroGroupID", out var hero) && N(p, "equipType", out var slot))
            return new EquipSpecialGear(serial, hero, slot);
        if (!SpecialEquipmentService.IsTicket(type) || !L(p, "ticketISN", out var ticket) || ticket <= 0 ||
            !N(p, "targetItemID", out var id) || id <= 0) return null;
        var target = L(p, "materialISN", out var material) && material > 0 ? new SpecialGearTarget(material, 0, 0) :
            N(p, "heroGroupID", out hero) && N(p, "equipType", out slot) ? new SpecialGearTarget(0, hero, slot) : null;
        return target is null ? null : new ExchangeSpecialGear(target, type, ticket, id);
    }

    private static SpecialGearTarget? Target(IReadOnlyDictionary<string, string> p) =>
        L(p, "sourceISN", out var source) && N(p, "heroGroupID", out var hero) && N(p, "equipType", out var slot)
            ? new(source, hero, slot) : null;

    private static string[]? List(IReadOnlyDictionary<string, string> p, string key)
    {
        if (!p.TryGetValue(key, out var encoded)) return null;
        try { return Encoding.ASCII.GetString(Convert.FromBase64String(encoded)).Split(','); }
        catch (FormatException) { return null; }
    }

    private static long[]? MaterialIds(IReadOnlyDictionary<string, string> p)
    {
        if (List(p, "materialISN") is not { } entries) return null;
        var ids = new long[entries.Length];
        for (var i = 0; i < entries.Length; i++)
            if (!TryLong(entries[i], out ids[i]) || ids[i] <= 0) return null;
        return ids;
    }

    private static Dictionary<long, long>? MaterialAmounts(IReadOnlyDictionary<string, string> p)
    {
        if (List(p, "materialISN") is not { } entries) return null;
        var amounts = new Dictionary<long, long>();
        foreach (var entry in entries)
        {
            var pair = entry.Split('-');
            if (pair.Length != 2 || !TryLong(pair[0], out var isn) || isn <= 0 || !TryLong(pair[1], out var qty) ||
                qty <= 0 || !amounts.TryAdd(isn, qty)) return null;
        }
        return amounts;
    }

    private static Dictionary<int, int[]>? Contents(IReadOnlyDictionary<string, string> p)
    {
        if (List(p, "specialEquipContentsInfo") is not { } entries) return null;
        var contents = new Dictionary<int, int[]>();
        foreach (var entry in entries)
        {
            var colon = entry.Split(':');
            if (colon.Length != 2 || !TryInt(colon[0], out var slot) || slot is not (1 or 2)) return null;
            var modes = colon[1].Split('-');
            if (modes.Length != 2 || !TryInt(modes[0], out var first) || !TryInt(modes[1], out var second) ||
                !contents.TryAdd(slot, [first, second])) return null;
        }
        return contents;
    }

    private static bool N(IReadOnlyDictionary<string, string> p, string key, out int n) => TryInt(p.GetValueOrDefault(key), out n);
    private static bool L(IReadOnlyDictionary<string, string> p, string key, out long n) => TryLong(p.GetValueOrDefault(key), out n);
    private static bool TryInt(string? value, out int n) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out n);
    private static bool TryLong(string? value, out long n) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out n);
}
