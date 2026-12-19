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
}
