using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.GiantBoss;

public sealed record GiantBossDeck(int Number, int[] Heroes, int Dealer, int BuffPreset);

public sealed class GiantBossLobby(IAccountReceiptStore accounts)
{
    private const string Field = "wrmpi";

    public static int DayOfWeek(long now) =>
        (int)DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(TimeSpan.FromHours(9)).DayOfWeek + 1;

    // The daily projection is local. Do not turn imported, undated fields into today's history.
    private const string DailyField = "giantBossDaily";

    internal static void RecordVictory(Account account, long now, int[] deployed, Dictionary<int, int> counts)
    {
        var day = GiantBossContent.Date(now).DayNumber;
        var state = AccountProgressFragments.Read(account, DailyField) as JsonObject ?? new();
        var used = (int?)state["day"] == day && state["usedHeroes"] is JsonArray heroes
            ? heroes.Select(h => (int)h!).ToArray() : [];
        state["day"] = day;
        state["usedHeroes"] = HeroList(used.Concat(deployed).Distinct().Order());
        state["rewardCnt"] = new JsonArray(counts.OrderBy(row => row.Key).Select(row => (JsonNode)new JsonObject
            { ["lGroup"] = row.Key, ["rCnt"] = row.Value }).ToArray());
        AccountProgressFragments.Save(account, DailyField, state);
    }

    public JsonObject View(Account account, long now)
    {
        var lobby = AccountProgressFragments.Read(account, Field) as JsonObject ?? new JsonObject();
        if (!lobby.ContainsKey("deckList")) lobby["deckList"] = LegacyDecks(account);
        if (!lobby.ContainsKey("usedHeroes")) lobby["usedHeroes"] = new JsonArray();
        if (!lobby.ContainsKey("rewardCnt")) lobby["rewardCnt"] = new JsonArray();
        if (AccountProgressFragments.Read(account, DailyField) is JsonObject daily && daily["day"] is not null)
        {
            var today = (int?)daily["day"] == GiantBossContent.Date(now).DayNumber;
            foreach (var field in new[] { "usedHeroes", "rewardCnt" })
                lobby[field] = today ? daily[field]?.DeepClone() : new JsonArray();
        }
        return lobby;
    }

    public Task<JsonObject?> SaveAsync(AccountSession session, GiantBossDeck[] changes, string? fingerprint,
        Func<Account, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancel) =>
        {
            var key = fingerprint is null ? null : $"giantBoss:decks:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancel) is not null) return respond(account, now);

            if (changes.Length > 0)
            {
                // Save just the preset field. Compatibility defaults are derived at read time.
                var saved = AccountProgressFragments.Read(account, Field) as JsonObject ?? new JsonObject();
                var entries = saved.ContainsKey("deckList")
                    ? saved["deckList"] as JsonArray ?? new JsonArray()
                    : LegacyDecks(account);
                var byNumber = new Dictionary<int, JsonObject>();
                foreach (var entry in entries.OfType<JsonObject>())
                    if ((int?)entry["deckNo"] is { } id) byNumber.TryAdd(id, entry);
                foreach (var change in changes)
                {
                    if (!byNumber.TryGetValue(change.Number, out var entry))
                    {
                        entry = new JsonObject { ["deckNo"] = change.Number };
                        entries.Add(entry);
                        byNumber.Add(change.Number, entry);
                    }
                    entry["hGIDList"] = HeroList(change.Heroes);
                    entry["dealerIndex"] = change.Dealer;
                    entry["teamBuffPreset"] = change.BuffPreset;
                }
                if (entries.Parent is null) saved["deckList"] = entries;
                AccountProgressFragments.Save(account, Field, saved);
            }
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = "{}" });
            return respond(account, now);
        }, token);

    private static JsonArray LegacyDecks(Account account)
    {
        var result = new JsonArray();
        if (AccountProgressFragments.Read(account, "giantBoss")?["decks"] is not JsonObject decks) return result;
        foreach (var (number, preset) in decks)
        {
            if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                preset is not JsonObject row || row["heroes"] is not JsonArray heroes) continue;
            var projected = row.DeepClone().AsObject();
            projected["deckNo"] = id;
            projected["hGIDList"] = heroes.DeepClone();
            projected["dealerIndex"] = row["dealer"]?.DeepClone();
            projected["teamBuffPreset"] = row["buffPreset"]?.DeepClone();
            projected.Remove("heroes");
            projected.Remove("dealer");
            projected.Remove("buffPreset");
            result.Add(projected);
        }
        return result;
    }

    private static JsonArray HeroList(IEnumerable<int> heroes) =>
        new(heroes.Select(hero => (JsonNode?)JsonValue.Create(hero)).ToArray());
}
