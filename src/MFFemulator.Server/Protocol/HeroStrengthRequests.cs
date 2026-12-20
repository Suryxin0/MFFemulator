using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class HeroStrengthRequests(AccountAdministration accounts, HeroStrength strength)
{
    public async Task ProjectAsync(JsonObject desc, Account account, IReadOnlyDictionary<string, string> fields, CancellationToken token)
    {
        if (!Number(fields, "hgi", out var group)) return;
        var ladder = strength.Rankings(await accounts.ReadHeroStrengthCandidatesAsync(token), group);
        var standing = Array.FindIndex(ladder, row => row.Account.Id == account.Id);
        desc["hgi"] = group;
        desc.Remove("scr");
        desc.Remove("rank");
        if (standing >= 0)
        {
            desc["scr"] = ladder[standing].Score;
            desc["rank"] = standing + 1;
        }
        if (!IsSet(fields.GetValueOrDefault("wi"))) return;
        const int pageSize = 20;
        var page = Number(fields, "pg", out var requested) ? Math.Max(1, requested) : 1;
        var rows = ladder.Select((entry, index) => (entry, Place: index + 1));
        var offset = (page - 1) * (long)pageSize;
        desc["tr"] = new JsonArray((offset >= ladder.Length ? [] : rows.Skip((int)offset).Take(pageSize))
            .Select(row => (JsonNode)new JsonObject
            {
                ["uID"] = row.entry.Account.Id, ["hgi"] = group, ["rank"] = row.Place,
                ["scr"] = row.entry.Score, ["nick"] = PlayerProfile.EncodedNickname(row.entry.Account),
            }).ToArray());
    }
}
