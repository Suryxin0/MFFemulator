using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Server.Protocol;

internal static class AgentRequests
{
    public static AgentAction? Parse(string operation, IReadOnlyDictionary<string, string> fields)
    {
        if (operation == "ResetAgentSkill") return new ResetAgentPoints();
        if (operation == "SelectAgentSkill" && ReadPairs(fields.GetValueOrDefault("select")) is { } points &&
            points.All(x => x.Key <= int.MaxValue))
            return new SelectAgentPoints(points.Select(x => new AgentPoint((int)x.Key, x.Value)).ToArray());
        if (operation == "UpgradeAgentEnchantEXP" && ReadNumber(fields.GetValueOrDefault("tokenISN"), out var token) &&
            ReadPairs(fields.GetValueOrDefault("items")) is { Count: > 0 } materials)
            return new EnchantAgent(token, materials);
        return null;
    }

    public static JsonObject Project(Account account, AgentResult result, long now)
    {
        var desc = new JsonObject { ["aro"] = result.Progress, ["ugi"] = CurrencyChanges.Project(account) };
        if (result.ChangedItems.Count != 0)
            desc["updateItemList"] = new JsonArray(result.ChangedItems.Select(x => (JsonNode?)InventoryChanges.ProjectItem(x)).ToArray());
        return new() { ["err"] = 0, ["now"] = now, ["desc"] = desc };
    }

    public static JsonObject ProjectRanks(IReadOnlyList<AgentRankEntry> ranking, long accountId, long now)
    {
        var mine = ranking.SingleOrDefault(x => x.Agent.AccountId == accountId);
        return new()
        {
            ["err"] = 0, ["now"] = now,
            ["desc"] = new JsonObject
            {
                ["agmyrank"] = new JsonObject { ["rank"] = mine?.Rank ?? 0 },
                ["agrank"] = new JsonArray(ranking.Select(x => (JsonNode?)new JsonObject
                {
                    ["uid"] = x.Agent.AccountId, ["rank"] = x.Rank, ["aglv"] = x.Agent.Level,
                    ["aggr"] = x.Agent.Grade, ["leaderHeroID"] = x.Agent.LeaderHero,
                    ["nick"] = x.Agent.Nickname is { } nickname
                        ? PlayerProfile.EncodeNickname(nickname) : PlayerProfile.EncodedNickname(x.Agent.AccountId, null),
                }).ToArray()),
            },
        };
    }

    private static Dictionary<long, int>? ReadPairs(string? value)
    {
        if (value is null) return null;
        var result = new Dictionary<long, int>();
        if (value.Length == 0) return result;
        string decoded;
        try
        {
            decoded = Encoding.ASCII.GetString(Convert.FromBase64String(value));
        }
        catch (FormatException)
        {
            return null;
        }
        foreach (var part in decoded.Split(','))
        {
            var pair = part.Split(':');
            if (pair.Length != 2 || !ReadNumber(pair[0], out var id) ||
                !int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out var amount) ||
                amount <= 0 || !result.TryAdd(id, amount)) return null;
        }
        return result;
    }

    private static bool ReadNumber(string? value, out long number) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;
}
