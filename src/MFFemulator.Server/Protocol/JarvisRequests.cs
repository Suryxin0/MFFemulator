using System.Globalization;
using System.Text;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Server.Protocol;

internal static class JarvisRequests
{
    // 12.4.1 TUTORIAL: TEAM_BUFF_ITEM, TEAM_BUFF_ITEM_UPGRADE and TEAM_BUFF_ITEM_CHANGE.
    public static bool TryReadTutorial(IReadOnlyDictionary<string, string> p, out int tutorial) =>
        Number(p.GetValueOrDefault("tutoID"), out tutorial) && tutorial is 187 or 188 or 189;

    public static JarvisAction? Parse(string operation, IReadOnlyDictionary<string, string> p) => operation switch
    {
        "TeamBuffDataLockUnLock" when Number(p.GetValueOrDefault("dataID"), out var item) && item > 0 &&
            p.GetValueOrDefault("lockYN") is "0" or "1" => new LockJarvisData(item, p["lockYN"] == "1"),
        "SaveTeamBuffPreset" => Preset(Decode(p.GetValueOrDefault("changePresetRawData"))),
        "UpgradeTeamBuffItem" or "ChangeTeamBuffOption" when Number(p.GetValueOrDefault("teamBuffID"), out var item) &&
            item > 0 && Materials(Decode(p.GetValueOrDefault("materialISNList"))) is { } materials =>
            new GrowJarvisItem(item, materials, operation == "ChangeTeamBuffOption"),
        "BreakTeamBuffData" when Disassembly(Decode(p.GetValueOrDefault("breakData"))) is { } data => new BreakJarvisData(data),
        _ => null,
    };

    private static SaveJarvisPreset? Preset(string? text)
    {
        if (text is null) return null;
        var pair = text.Split(':');
        if (pair.Length != 2 || !Number(pair[0], out var preset)) return null;
        var entries = pair[1].Split('-');
        var slots = new int[entries.Length];
        for (var i = 0; i < entries.Length; i++)
            if (entries[i].Length > 0 && !Number(entries[i], out slots[i])) return null;
        return new(preset, slots);
    }

    private static long[]? Materials(string? text)
    {
        if (text is null) return null;
        // The client appends a comma after each ordinary inventory material.
        var ids = text.TrimEnd(',').Split(',', StringSplitOptions.RemoveEmptyEntries);
        var result = new long[ids.Length];
        for (var i = 0; i < ids.Length; i++)
            if (!long.TryParse(ids[i], NumberStyles.None, CultureInfo.InvariantCulture, out result[i]) || result[i] <= 0) return null;
        return result;
    }

    private static Dictionary<int, int>? Disassembly(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var values = new Dictionary<int, int>();
        foreach (var entry in text.Split(','))
        {
            var pair = entry.Split(':');
            if (pair.Length != 2 || !Number(pair[0], out var id) || !Number(pair[1], out var quantity) ||
                id <= 0 || quantity <= 0 || !values.TryAdd(id, quantity)) return null;
        }
        return values;
    }

    private static string? Decode(string? raw)
    {
        if (raw is null) return null;
        try { return Encoding.ASCII.GetString(Convert.FromBase64String(raw)); }
        catch (FormatException) { return null; }
    }

    private static bool Number(string? text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
