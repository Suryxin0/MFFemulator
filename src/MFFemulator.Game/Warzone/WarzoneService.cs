using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Warzone;

public sealed record WarzoneLobby(WarzoneSeason? Season, JsonObject Player, JsonObject? Pass);

public sealed class WarzoneService(WarzoneContent content, IAccountReceiptStore receipts)
{
    public const string PlayerField = "wzInfo";

    public WarzoneLobby Lobby(Account account, long now)
    {
        var season = content.LobbySeasonAt(now);
        return new(season, WarzoneBattleService.DisplayPlayer(account, season?.Id ?? 0, now),
            WarzoneBattleService.PassInfo(account, season?.Id ?? 0));
    }

    public static JsonObject? SavedPlayer(Account account) => AccountProgressFragments.Read(account, PlayerField) as JsonObject;

    public static bool HasSavedRoster(Account account) => SavedPlayer(account)?["defaultDeck"] is JsonArray slots &&
        slots.OfType<JsonValue>().Any(value => value.TryGetValue<string>(out var text) && WarzoneDeckSlot.Parse(text)?.HeroGroup > 0);

    public Task<JsonObject?> SaveDeckAsync(AccountSession session, WarzoneDeck deck, string? fingerprint,
        Func<WarzoneDeck, long, JsonObject> respond, CancellationToken cancellationToken) =>
        receipts.ExecuteGrowthAsync<JsonObject>(session, async (account, store, now, token) =>
        {
            var key = fingerprint is null ? null : "warzone:deck:" + fingerprint;
            if (key is not null && await store.FindAsync(key, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();

            var groupIds = account.Characters.Select(row => (int?)JsonNode.Parse(row.DetailsJson)?["gid"]).ToHashSet();
            if (deck.Slots.Any(row => row.HeroGroup != 0 && !groupIds.Contains(row.HeroGroup))) return null;
            var player = ReadPlayer(account);
            player["defaultDeck"] = new JsonArray(deck.Slots.Select(row => (JsonNode?)JsonValue.Create(row.Save())).ToArray());
            player["teamBuffPreset"] = deck.TeamBuffPreset;
            AccountProgressFragments.Save(account, PlayerField, player);
            var response = respond(deck, now);
            if (key is not null) store.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    internal static JsonObject ReadPlayer(Account account) =>
        SavedPlayer(account) ?? new JsonObject
        {
            ["trrCount"] = 0, ["tTrophy"] = 0, ["bTime"] = 0, ["defaultDeck"] = new JsonArray(),
            ["bList"] = new JsonArray(), ["twCount"] = 0, ["bwsCount"] = 0, ["lCount"] = 0,
            ["teamBuffPreset"] = 1, ["wCount"] = 0, ["sID"] = 0, ["bbScore"] = 0, ["rCount"] = 0,
            ["wsCount"] = 0, ["coCount"] = 0, ["tlCount"] = 0, ["prevRank"] = 0, ["prevScore"] = 0,
            ["gameKey"] = 0, ["prevLeague"] = 0, ["bLeague"] = 0,
        };
}
