using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class HeroAddonRequests(HeroAddonService service)
{
    public async Task<JsonObject?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> fields, CancellationToken token)
    {
        if (!Number(fields, "heroGroupID", out var group)) return null;
        var action = Parse(operation, group, fields);
        if (action is null) return null;
        var fingerprint = fields.ContainsKey("cKey") ? $"{operation}:{MutationFingerprint.For(fields)}" : null;
        var result = await service.ExecuteAsync(session, action, fingerprint, token);
        if (result is null) return null;
        var desc = new JsonObject
        {
            ["hero"] = result.Hero.DeepClone(), ["ugi"] = result.Ugi.DeepClone(), ["aro"] = result.Aro.DeepClone()
        };
        if (result.Items is { } items)
            desc["updateItemList"] = new JsonArray(items.Select(item => item.DeepClone()).ToArray());
        if (result.Rank is { } rank)
        {
            desc["successType"] = rank.SuccessType;
            desc["addPoint"] = rank.AddPoint;
            if (rank.TotalTryCount is { } tries) desc["totalTryCount"] = tries;
            if (rank.TotalAddPoint is { } total) desc["totalAddPoint"] = total;
        }
        return Reply(result.Now, desc);
    }

    private static HeroAddonAction? Parse(string operation, int group, IReadOnlyDictionary<string, string> fields) =>
        operation switch
        {
            "OpenHeroAddon" => new OpenHeroAddon(group),
            "EnchantHeroAddon" when Number(fields, "targetLevel", out var level) => new EnchantHeroAddon(group, level),
            "RankUpHeroAddon" when fields.GetValueOrDefault("isAuto") is "0" or "1" =>
                new RankUpHeroAddon(group, fields["isAuto"] == "1"),
            "SelectAddonStat" when Allocations(fields.GetValueOrDefault("selectStat")) is { } stats =>
                new SelectHeroAddonPoints(group, HeroAddonPoints.Stat, stats),
            "SelectAddonSkill" when Allocations(fields.GetValueOrDefault("selectSkill")) is { } skills =>
                new SelectHeroAddonPoints(group, HeroAddonPoints.Skill, skills),
            "ResetAddonPoint" when fields.GetValueOrDefault("resetType") is "1" or "2" =>
                new ResetHeroAddonPoints(group, fields["resetType"] == "1" ? HeroAddonPoints.Stat : HeroAddonPoints.Skill),
            _ => null
        };

    private static Dictionary<int, int>? Allocations(string? encoded)
    {
        if (encoded is null) return null;
        string wire;
        try { wire = Encoding.ASCII.GetString(Convert.FromBase64String(encoded.Replace(' ', '+'))); }
        catch (FormatException) { return null; }
        var points = new Dictionary<int, int>();
        foreach (var entry in wire.Split(','))
        {
            var fields = entry.Split('-');
            if (fields.Length != 2 ||
                !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var level) ||
                !points.TryAdd(id, level)) return null;
        }
        return points;
    }
}
