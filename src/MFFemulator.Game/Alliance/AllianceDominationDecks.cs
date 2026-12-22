using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Alliance;

public sealed record DominationDeckUpdate(int Number, int[] First, int[] Second);

public sealed partial class AllianceDominationService
{
    private const string DeckField = "allianceDominationDecks";

    private static JsonArray ReadDecks(Account account) =>
        AccountProgressFragments.Read(account, DeckField) as JsonArray ?? new JsonArray();

    public Task<JsonObject?> SaveDecksAsync(AccountSession session, DominationDeckUpdate[] updates, string? fingerprint,
        Func<JsonArray, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, _, receipts, _, now, cancel) =>
        {
            var stored = ReadDecks(account);
            var key = Receipt("decks", fingerprint);
            if (key is not null && await receipts.FindAsync(key, cancel) is not null) return respond(stored, now);
            if (updates.Length == 0) return respond(stored, now);

            var owned = account.Characters.Select(row => (int?)JsonNode.Parse(row.DetailsJson)?["gid"] ?? 0).ToHashSet();
            if (updates.Any(change => change.Number >= content.Domination.SavedDeckCount ||
                change.First.Concat(change.Second).Any(group => group != 0 && !owned.Contains(group)))) return null;
            var index = new Dictionary<int, JsonObject>();
            foreach (var row in stored.OfType<JsonObject>())
                if ((int?)row["deckNo"] is { } number) index.TryAdd(number, row);
            foreach (var change in updates)
            {
                if (!index.TryGetValue(change.Number, out var deck))
                {
                    deck = new JsonObject { ["deckNo"] = change.Number };
                    stored.Add(deck);
                    index.Add(change.Number, deck);
                }
                deck["firstDeck"] = Groups(change.First);
                deck["secondDeck"] = Groups(change.Second);
            }
            AccountProgressFragments.Save(account, DeckField, stored);
            var response = respond(stored, now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = "{}" });
            return response;
        }, token);

    private static JsonArray Groups(IEnumerable<int> groups) =>
        new(groups.Select(group => (JsonNode?)JsonValue.Create(group)).ToArray());
}
