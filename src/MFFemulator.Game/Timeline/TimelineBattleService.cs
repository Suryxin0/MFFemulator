using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Timeline;

public sealed record TimelineMatch(JsonObject Opponent, int Deck, int Start, int Replacements, long MatchedAt, long? GameKey = null)
{
    public long OpponentId => (long)Opponent["uID"]!;
    public long NextPrice => 500 + 100L * Replacements;
}

public sealed record TimelineSettlement(long GameKey, int Result, int PreviousPoints, int AddedPoints,
    int AllKillBonus, int Tokens, JsonArray Items, int FuturePassPoints = 0);

public sealed class TimelineBattleService(ITimelineAccountStore store, TimelineState state, TimelineOpponentCatalog catalog,
    RewardInventory inventory, Func<int, int>? choose = null, FuturePassService? futurePass = null)
{
    public const int WinPoints = 25;
    public const int LossPoints = -20;
    public const int Medal = 116;
    public const int DailyRewardLimit = 15;
    private const int WinMedals = 210;
    private const int LossMedals = 160;
    private const int RechargeCost = 125;
    private readonly Func<int, int> pick = choose ?? Random.Shared.Next;

    public Task<JsonObject?> MatchAsync(AccountSession session, bool free, int deck, int start, string? requestKey,
        Func<TimelinePlayer, TimelineRoster, JsonObject> snapshot, Func<Account, TimelineMatch, long, JsonObject> respond,
        CancellationToken token) => store.ExecuteTimelineAsync<JsonObject>(session, async (account, directory, receipts, now, ct) =>
    {
        var progress = TimelineState.Saved(account) ?? new JsonObject();
        var previous = Read<TimelineMatch>(progress["match"]);
        var receiptKey = requestKey is null ? null : "timeline:match:" + requestKey;
        if (await Find<TimelineMatch>(receipts, receiptKey, ct) is { } replayed)
            return respond(account, previous ?? replayed, now);

        if (free && previous is { GameKey: null })
        {
            Save(receipts, receiptKey, previous);
            return respond(account, previous, now);
        }
        var replace = !free && previous is { GameKey: null };
        if (replace && account.Balances.Single(row => row.Resource == "gcoin").Amount < previous!.NextPrice)
            return null;
        var lastOpponent = previous?.OpponentId ?? (long?)progress["lastOpponent"];
        var opponent = await SelectOpponent(account, directory, lastOpponent, snapshot, ct);
        if (opponent is null) return null;

        if (replace) CurrencyChanges.Spend(account, "gcoin", previous!.NextPrice);
        var match = new TimelineMatch(opponent, deck, start, replace ? checked(previous!.Replacements + 1) : 0, now);
        progress["match"] = JsonSerializer.SerializeToNode(match);
        AccountProgressFragments.Save(account, TimelineState.ProgressField, progress);
        Save(receipts, receiptKey, match);
        return respond(account, match, now);
    }, token);

    public Task<JsonObject?> StartAsync(AccountSession session, int deck, int start, string? requestKey,
        Func<Account, TimelineMatch, long, JsonObject> respond, CancellationToken token) =>
        store.ExecuteTimelineAsync<JsonObject>(session, async (account, _, receipts, now, ct) =>
        {
            var receiptKey = requestKey is null ? null : "timeline:start:" + requestKey;
            if (await Find<TimelineMatch>(receipts, receiptKey, ct) is { } replayed)
                return respond(account, replayed, now);
            if (TimelineState.Saved(account) is not { } progress || Read<TimelineMatch>(progress["match"]) is not { } match)
                return null;
            if (match.GameKey is not null)
            {
                Save(receipts, receiptKey, match);
                return respond(account, match, now);
            }
            var arena = state.ForBattle(progress, now);
            var life = (int)arena["arenaLife"]!;
            if (life <= 0) return null;

            var key = Math.Max(now, checked(((long?)progress["lastGameKey"] ?? 0L) + 1));
            match = match with { Deck = deck, Start = start, GameKey = key };
            arena["arenaLife"] = life - 1;
            progress["lastGameKey"] = key;
            progress["match"] = JsonSerializer.SerializeToNode(match);
            AccountProgressFragments.Save(account, TimelineState.ProgressField, progress);
            Save(receipts, BattleKey("run", key), match);
            Save(receipts, receiptKey, match);
            return respond(account, match, now);
        }, token);

    public Task<JsonObject?> RechargeAsync(AccountSession session, string? requestKey,
        Func<Account, long, JsonObject> respond, CancellationToken token) =>
        store.ExecuteTimelineAsync<JsonObject>(session, async (account, _, receipts, now, ct) =>
        {
            var key = requestKey is null ? null : "timeline:recharge:" + requestKey;
            if (await Find<JsonObject>(receipts, key, ct) is not null) return respond(account, now);
            var progress = TimelineState.Saved(account) ?? new JsonObject();
            var arena = state.ForBattle(progress, now);
            if ((int?)arena["arenaLife"] != 0 || (int?)arena["dailyRechargeCnt"] is > 0 ||
                !CurrencyChanges.TrySpendCrystals(account, RechargeCost)) return null;
            arena["arenaLife"] = arena["arenaMaxLife"]!.DeepClone();
            arena["dailyRechargeCnt"] = 1;
            AccountProgressFragments.Save(account, TimelineState.ProgressField, progress);
            Save(receipts, key, new JsonObject());
            return respond(account, now);
        }, token);

    public Task<JsonObject?> FinishAsync(AccountSession session, long key, int result, bool allKill,
        Func<Account, TimelineSettlement, long, JsonObject> respond, CancellationToken token) =>
        store.ExecuteTimelineAsync<JsonObject>(session, async (account, _, receipts, now, ct) =>
        {
            var finishKey = BattleKey("finish", key);
            if (await Find<TimelineSettlement>(receipts, finishKey, ct) is { } replayed)
                return respond(account, replayed with { FuturePassPoints = 0 }, now);
            if (await Find<TimelineMatch>(receipts, BattleKey("run", key), ct) is not { } run ||
                TimelineState.Saved(account) is not { } progress) return null;

            var arena = state.ForBattle(progress, now);
            var weekEnd = TimelineState.NextObservedWeeklyReset(now);
            progress["weeklyResetsAt"] ??= weekEnd;
            arena["nextWeeklyResetTime"] = weekEnd;
            var won = result == 1;
            var allKillBonus = won && allKill ? 5 : 0;
            var before = state.Points(account);
            var points = Math.Max(0, checked(before + (won ? WinPoints : LossPoints) + allKillBonus));
            arena["leagueID"] ??= state.League(account);
            arena["arenaPoint"] = points;
            arena["maxArenaPoint"] = Math.Max((int?)arena["maxArenaPoint"] ?? before, points);
            arena["maxLeagueID"] ??= arena["leagueID"]!.DeepClone();
            Increment(arena, "weeklyPlayCount");
            DailyAchievementEvents.Record(account, DailyAchievementActivity.TimelinePlayed);
            if (won) AchievementEvent.Record(account, AchievementActivity.TimelineVictory);
            Increment(arena, won ? "weeklyWinCount" : "weeklyLoseCount");
            Increment(arena, won ? "totalWinCount" : "totalLoseCount");
            var streak = won ? checked(((int?)arena["winStreak"] ?? 0) + 1) : 0;
            if (won) AchievementEvent.Record(account, AchievementActivity.TimelineWinStreak, amount: streak);
            arena["winStreak"] = streak;
            arena["maxWinStreak"] = Math.Max((int?)arena["maxWinStreak"] ?? 0, streak);

            var quantity = ((int?)arena["dailyRewardCnt"] ?? 0) < DailyRewardLimit ? (won ? WinMedals : LossMedals) : 0;
            var items = new JsonArray();
            if (quantity > 0)
            {
                items = new JsonArray(inventory.GrantFixed(account, 100, Medal, quantity)
                    .Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray());
                Increment(arena, "dailyRewardCnt");
                arena["lastDailyRewardTime"] = now;
            }

            var history = progress["normalHistory"] as JsonArray;
            if (history is null)
            {
                history = new();
                progress["normalHistory"] = history;
            }
            history.Insert(0, new JsonObject
            {
                ["uID"] = run.OpponentId, ["nick"] = run.Opponent["nick"]?.DeepClone(),
                ["gName"] = run.Opponent["gName"]?.DeepClone(), ["addArenaPoint"] = points - before,
                ["gameKey"] = key, ["result"] = result, ["revengeComplete"] = false,
                ["buffList"] = run.Opponent["buffList"]?.DeepClone() ?? new JsonArray(),
            });
            progress["lastOpponent"] = run.OpponentId;
            if ((long?)progress["match"]?[nameof(TimelineMatch.GameKey)] == key)
                progress.Remove("match");
            AccountProgressFragments.Save(account, TimelineState.ProgressField, progress);
            var passPoints = futurePass?.RecordStage(account, 5, now) ?? 0;
            var settlement = new TimelineSettlement(key, result, before, points - before, allKillBonus, quantity, items, passPoints);
            Save(receipts, finishKey, settlement);
            return respond(account, settlement, now);
        }, token);

    private async Task<JsonObject?> SelectOpponent(Account viewer, ITimelineDirectory directory, long? previous,
        Func<TimelinePlayer, TimelineRoster, JsonObject> snapshot, CancellationToken token)
    {
        var league = state.League(viewer);
        var candidates = (await directory.RankedPlayersAsync(token)).Where(player => player.Account.Id != viewer.Id &&
            state.League(player.Account) == league && TimelineRoster.Read(player.Account) is not null).ToArray();
        var alternative = candidates.Where(player => player.Account.Id != previous).ToArray();
        var offline = catalog.Candidates(league, previous);
        if (alternative.Length == 0 && offline.Any(row => row.Id != previous))
            return offline[pick(offline.Count)].Snapshot();
        var local = alternative.Length == 0 ? candidates : alternative;
        if (local.Length == 0) return offline.Count == 0 ? null : offline[pick(offline.Count)].Snapshot();
        var selected = await directory.OpponentAsync(local[pick(local.Length)].Account.Id, token);
        return selected is not null && TimelineRoster.Read(selected.Account) is { } roster ? snapshot(selected, roster) : null;
    }

    private static void Increment(JsonObject node, string field) => node[field] = checked(((int?)node[field] ?? 0) + 1);

    private static string BattleKey(string type, long gameKey) => string.Create(CultureInfo.InvariantCulture, $"timeline:{type}:{gameKey}");

    private static T? Read<T>(JsonNode? value) where T : class => value?.Deserialize<T>();

    private static async Task<T?> Find<T>(IHeroGrowthReceiptStore receipts, string? key, CancellationToken token) where T : class =>
        key is not null && await receipts.FindAsync(key, token) is { } row ? JsonSerializer.Deserialize<T>(row.ValueJson) : null;

    private static void Save<T>(IHeroGrowthReceiptStore receipts, string? key, T response)
    {
        if (key is not null)
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = JsonSerializer.Serialize(response) });
    }
}
