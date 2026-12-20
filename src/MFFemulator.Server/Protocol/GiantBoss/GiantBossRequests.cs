using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.GiantBoss;
using MFFemulator.Infrastructure.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol.GiantBoss;

internal sealed class GiantBossRequests(AccountAdministration accounts, GiantBossService giantBoss)
{
    internal static bool Handles(string operation) =>
        operation is "GetWorldRaidMultiInfo" or "UpdateDeckWorldRaidMulti";

    public async Task<JsonObject?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> fields, long now, CancellationToken cancellationToken)
    {
        if (operation == "UpdateDeckWorldRaidMulti")
        {
            if (DecodeDecks(fields.GetValueOrDefault("updateDeck")) is not { } decks) return null;
            var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
            return await giantBoss.SaveDecksAsync(session, decks, fingerprint, Respond, cancellationToken);
        }

        var account = await accounts.LoadGameAccountAsync(session, cancellationToken);
        return account is null ? null : Respond(account, now);
    }

    internal void WriteInfo(JsonObject desc, Account account, long now)
    {
        desc["dayOfWeek"] = GiantBossContent.Day(now);
        desc["wrmpi"] = new JsonObject
        {
            ["usedHeroes"] = new JsonArray(),
            ["rewardCnt"] = new JsonArray(),
            ["deckList"] = new JsonArray(giantBoss.Decks(account).Select(deck => (JsonNode)new JsonObject
            {
                ["deckNo"] = deck.Slot,
                ["hGIDList"] = new JsonArray(deck.Heroes.Select(hero => (JsonNode?)JsonValue.Create(hero)).ToArray()),
                ["dealerIndex"] = deck.Dealer,
                ["teamBuffPreset"] = deck.BuffPreset,
            }).ToArray()),
        };
    }

    private JsonObject Respond(Account account, long now)
    {
        var desc = new JsonObject();
        WriteInfo(desc, account, now);
        return Reply(now, desc);
    }

    private static GiantBossDeck[]? DecodeDecks(string? encoded)
    {
        if (encoded is null) return null;
        string payload;
        try { payload = Encoding.UTF8.GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return null; }
        if (payload.Length == 0) return [];

        var decks = new List<GiantBossDeck>();
        foreach (var row in payload.Split(','))
        {
            var parts = row.Split(':');
            if (parts.Length != 4 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var slot) ||
                !int.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var dealer) ||
                !int.TryParse(parts[3], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var preset))
                return null;

            var heroIds = parts[1].Length == 0 ? [] : parts[1].Split('-');
            var heroes = new int[heroIds.Length];
            for (var index = 0; index < heroIds.Length; index++)
                if (!int.TryParse(heroIds[index], NumberStyles.None, CultureInfo.InvariantCulture, out heroes[index]))
                    return null;

            decks.Add(new(slot, heroes, dealer, preset));
        }
        return decks.ToArray();
    }
}
