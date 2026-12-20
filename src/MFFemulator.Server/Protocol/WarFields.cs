using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Story;

namespace MFFemulator.Server.Protocol;

internal static class WarFields
{
    internal static JsonArray RewardRows(IEnumerable<WarReward> rewards) =>
        new(rewards.Select(reward => (JsonNode)new JsonObject
        {
            ["type"] = reward.Type, ["value"] = reward.Value, ["qty"] = reward.Quantity,
            ["id"] = 0, ["hl"] = 0, ["orderID"] = 0,
        }).ToArray());

    internal static bool Number(IReadOnlyDictionary<string, string> fields, string name, out int value) =>
        int.TryParse(fields.GetValueOrDefault(name), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    internal static bool IsSet(string? value) => value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    internal static JsonObject Reply(long now, JsonObject desc) => new() { ["err"] = 0, ["now"] = now, ["desc"] = desc };
}
