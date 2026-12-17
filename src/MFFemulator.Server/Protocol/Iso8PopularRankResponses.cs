using System.Text.Json.Nodes;

namespace MFFemulator.Server.Protocol;

/// <summary>Historical popularity is display-only; it never feeds set rerolls or account state.</summary>
public sealed class Iso8PopularRankResponses(string path, StartupResponses startup)
{
    private readonly JsonObject snapshots = JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    public const string Iso8RankType = "10";

    public JsonObject? Project(IReadOnlyDictionary<string, string> parameters, long now)
    {
        if (parameters.GetValueOrDefault("value2") != "0"
            || !int.TryParse(parameters.GetValueOrDefault("value1"), out var group) || group <= 0)
            return null;

        var groups = snapshots["groups"]!.AsObject();
        var fallback = (int)snapshots["defaultGroup"]!;
        var historical = groups[group.ToString()] ?? groups[fallback.ToString()]!;
        return new JsonObject
        {
            ["err"] = 0,
            ["now"] = now,
            ["desc"] = new JsonObject
            {
                ["ranks"] = historical.DeepClone(),
                ["value1"] = group,
                ["value2"] = 0,
                ["type"] = 10,
                ["updated"] = 1,
                ["version"] = snapshots["version"]!.DeepClone(),
                ["nslc"] = startup.Copy("SyncData", now)["desc"]!["nslc"]!.DeepClone()
            }
        };
    }
}
