using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

public sealed class PopularityRankRequests(PopularityRankStore ranks, Iso8PopularRankResponses iso8, StartupResponses startup)
{
    public static bool Handles(string operation, IReadOnlyDictionary<string, string> fields) =>
        TryRead(operation, fields, out _, out _, out _);

    public async Task<JsonObject?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> fields, long now, CancellationToken token)
    {
        if (!TryRead(operation, fields, out var type, out var filter, out var kind)) return null;
        var dayStart = PopularityRanking.DayStart(now);
        if (await ranks.ReadAsync(session, kind, filter, dayStart, token) is not { } rows) return null;
        if (kind == PopularityKind.Iso8 && rows.Length == 0) return iso8.Project(fields, now);
        var desc = new JsonObject
        {
            ["ranks"] = new JsonArray(rows.Select(row => (JsonNode)new JsonObject
            {
                ["id"] = row.Id, ["rank"] = row.Place, ["rate"] = row.Rate,
                ["ud"] = -9_999_999
            }).ToArray()),
            ["type"] = type, ["updated"] = 1, ["version"] = dayStart,
            ["nslc"] = startup.Copy("SyncData", now)["desc"]!["nslc"]!.DeepClone(),
        };
        if (operation == "UsedHeroRank")
        {
            desc["value1"] = filter;
            desc["value2"] = 0;
        }
        return new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
    }

    private static bool TryRead(string operation, IReadOnlyDictionary<string, string> fields,
        out int type, out int filter, out PopularityKind kind)
    {
        filter = 0;
        kind = default;
        if (!Number(fields, "rankType", out type)) return false;
        if (operation == "GetCostumeRank")
        {
            kind = type == 6 ? PopularityKind.UniformPurchase : PopularityKind.UniformUpgrade;
            return type is 6 or 7;
        }
        if (operation != "UsedHeroRank" || !Number(fields, "value2", out var value2) || value2 != 0 ||
            !Number(fields, "value1", out filter)) return false;
        switch (type)
        {
            case 1: kind = PopularityKind.RecentHero; return filter is >= 2 and <= 4;
            case 2: kind = PopularityKind.OverallHero; return filter is >= 2 and <= 4;
            case 8: kind = PopularityKind.ComicCard; return filter is 1 or 2;
            case 9: kind = PopularityKind.CustomGear; return filter > 0;
            case 10: kind = PopularityKind.Iso8; return filter > 0;
            default: return false;
        }
    }
}
