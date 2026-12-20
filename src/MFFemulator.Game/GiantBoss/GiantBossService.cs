using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.GiantBoss;

public sealed record GiantBossDeck(int Slot, int[] Heroes, int Dealer, int BuffPreset);

public sealed class GiantBossService(IAccountReceiptStore store)
{
    private const string Fragment = "giantBoss";

    public GiantBossDeck[] Decks(Account account) => Read(account)["decks"] is JsonObject decks
        ? decks.Select(pair => new GiantBossDeck(
            int.Parse(pair.Key, CultureInfo.InvariantCulture),
            pair.Value!["heroes"]!.AsArray().Select(hero => (int)hero!).ToArray(),
            (int)pair.Value["dealer"]!, (int)pair.Value["buffPreset"]!))
            .OrderBy(deck => deck.Slot).ToArray()
        : [];

    public Task<JsonObject?> SaveDecksAsync(AccountSession session, IReadOnlyList<GiantBossDeck> changes,
        string? fingerprint, Func<Account, long, JsonObject> respond, CancellationToken cancellationToken) =>
        store.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var receipt = fingerprint is null ? null : $"giantBoss:decks:{fingerprint}";
            // A delayed request must neither restore old settings nor send those settings to the client.
            if (receipt is not null && await receipts.FindAsync(receipt, token) is not null)
                return respond(account, now);

            var owned = account.Characters.Select(hero => (int?)JsonNode.Parse(hero.DetailsJson)?["gid"]).ToHashSet();
            if (changes.SelectMany(deck => deck.Heroes).Any(hero => hero != 0 && !owned.Contains(hero)))
                return null;

            var state = Read(account);
            var decks = state["decks"] as JsonObject ?? new JsonObject();
            foreach (var change in changes)
            {
                var slot = change.Slot.ToString(CultureInfo.InvariantCulture);
                var deck = decks[slot] as JsonObject ?? new JsonObject();
                deck["heroes"] = new JsonArray(change.Heroes.Select(hero => (JsonNode?)JsonValue.Create(hero)).ToArray());
                deck["dealer"] = change.Dealer;
                deck["buffPreset"] = change.BuffPreset;
                decks[slot] = deck;
            }

            state["decks"] = decks;
            AccountProgressFragments.Save(account, Fragment, state);
            if (receipt is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = receipt, ValueJson = "{}" });

            return respond(account, now);
        }, cancellationToken);

    private static JsonObject Read(Account account) =>
        AccountProgressFragments.Read(account, Fragment)?.AsObject() ?? new();
}
