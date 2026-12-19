using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Server.Protocol;

internal static class TutorialRequests
{
    public static bool TryReadId(IReadOnlyDictionary<string, string> fields, out int id) =>
        int.TryParse(fields.GetValueOrDefault("tutoID"), NumberStyles.None, CultureInfo.InvariantCulture, out id);

    // Zero-reward GUIDE entries for squad collection and J.A.R.V.I.S.
    public static bool CanComplete(int id) => id is 153 or 187 or 188 or 189;

    public static JsonObject Project(TutorialProgress completed) => new()
    {
        ["err"] = 0, ["now"] = completed.Now,
        ["desc"] = new JsonObject { ["tutorials"] = completed.Completed, ["ugi"] = completed.Currency },
    };
}
