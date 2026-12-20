using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Server.Protocol;

internal static class TutorialRequests
{
    public static bool TryReadId(IReadOnlyDictionary<string, string> fields, out int id) =>
        int.TryParse(fields.GetValueOrDefault("tutoID"), NumberStyles.None, CultureInfo.InvariantCulture, out id);

    public static JsonObject Project(TutorialProgress completed) => new()
    {
        ["err"] = 0, ["now"] = completed.Now,
        ["desc"] = new JsonObject { ["tutorials"] = completed.Completed, ["ugi"] = completed.Currency },
    };

    public static int[]? ReadTipIds(IReadOnlyDictionary<string, string> fields)
    {
        if (!fields.TryGetValue("tipID", out var input)) return null;
        var ids = input.Split(',');
        var result = new int[ids.Length];
        for (var i = 0; i < ids.Length; i++)
            if (!int.TryParse(ids[i], NumberStyles.None, CultureInfo.InvariantCulture, out result[i])) return null;
        return result;
    }

    public static JsonObject Project(GuidePopupProgress progress) => new()
    {
        ["err"] = 0, ["now"] = progress.Now,
        ["desc"] = new JsonObject { [progress.Field] = progress.Value },
    };
}
