using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Warzone;

public sealed record WarzoneCombatant(int Hero, long MaximumHealth, double Health);
public sealed record WarzoneBattleResult(int Score, int ScoreChange, bool Won, int PassPoints,
    IReadOnlyList<WarReward> Awards, IReadOnlyList<AccountItem> Items, WarzonePlacement Placement, long? ClearTicketsLeft);
public sealed record WarzonePlacement(int Rank, int Population);
public sealed record WarzoneStanding(Account Account, int Score, int Rank, int Wins, int Losses, int? FinalPopulation = null);

public sealed partial class WarzoneBattleService(IWarzoneAccountStore accounts, WarzoneContent content,
    RewardInventory inventory, MFFemulator.Game.Accounts.MailboxService mailbox)
{
    public const string StateField = "wzBattles";
    private const int InitialScore = 1000;
    private const string RunField = "warzoneSeason";
    private static readonly TimeSpan GameOffset = TimeSpan.FromHours(9);

    public Task<JsonObject?> MatchAsync(AccountSession session, bool reroll, string? fingerprint,
        Func<WarzonePeer, JsonObject> snapshot, Func<Account, JsonObject, JsonObject, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteWarzoneAsync<JsonObject>(session, async (account, _, receipts, store, now, cancel) =>
        {
            var key = fingerprint is null ? null : "warzone:match:" + fingerprint;
            if (await Replay(receipts, key, cancel) is { } replay) return replay;
            if (content.SeasonAt(now) is not { } season || !WarzoneService.HasSavedRoster(account)) return null;
            var state = State(account);
            var match = state["match"] as JsonObject;
            if ((int?)match?["season"] != season.Id) match = null;
            var previous = (long?)match?["id"];
            var count = (int?)match?["count"] ?? 0;
            if (match is not null && !reroll)
                return respond(account, PlayerFor(account, season.Id, now, count), match["opponent"]!.DeepClone().AsObject(), now);

            var score = (int?)FindSeason(state, season.Id)?["score"] ?? InitialScore;
            var candidates = (await store.WithWarzoneStateAsync(cancel)).Where(peer => peer.Id != account.Id && WarzoneService.HasSavedRoster(peer))
                .OrderBy(peer => peer.Id == previous)
                .ThenBy(peer => Math.Abs(((int?)FindSeason(State(peer), season.Id)?["score"] ?? InitialScore) - score))
                .ThenBy(peer => peer.Id).ToArray();
            if (candidates.Length == 0 || await store.FindAsync(candidates[0].Id, cancel) is not { } opponent) return null;
            if (match is not null && opponent.Account.Id == previous)
                return respond(account, PlayerFor(account, season.Id, now, count), match["opponent"]!.DeepClone().AsObject(), now);
            if (match is not null && count > 0)
            {
                var priceIndex = Math.Min(count, content.RerollGold.Keys.Max());
                var gold = content.RerollGold[priceIndex];
                if (account.Balances.Single(row => row.Resource == "gcoin").Amount < gold) return null;
                CurrencyChanges.Spend(account, "gcoin", gold);
            }

            var roster = snapshot(opponent);
            roster["bScore"] ??= (int?)FindSeason(State(opponent.Account), season.Id)?["score"] ?? InitialScore;
            count = match is null ? 0 : checked(count + 1);
            state["match"] = new JsonObject
            {
                ["id"] = opponent.Account.Id, ["generation"] = opponent.Account.Generation, ["season"] = season.Id,
                ["opponent"] = roster.DeepClone(), ["count"] = count,
            };
            Save(account, state);
            return Remember(receipts, key, respond(account, PlayerFor(account, season.Id, now, count), roster, now));
        }, token);

    public Task<JsonObject?> StartAsync(AccountSession session, WarzoneDeck deck, bool retry, string? fingerprint,
        Func<WarzonePeer, WarzoneDeck, JsonObject> snapshot, Func<Account, long, JsonObject, JsonObject, long, JsonObject> respond,
        CancellationToken token, int autoRun = 0, long ticketSerial = 0) =>
        accounts.ExecuteWarzoneAsync<JsonObject>(session, async (account, runs, _, store, now, cancel) =>
        {
            var key = fingerprint is null ? null : "warzone:start:" + fingerprint;
            if (key is not null && await runs.FindStartAsync(key, cancel) is { } replay)
                return JsonNode.Parse(replay.ValueJson)!["start"]!.DeepClone().AsObject();
            var state = State(account);
            var previousKey = (long?)state["active"] ?? 0;
            if (previousKey > 0 && await runs.FindAsync(Key(previousKey), cancel) is { } active &&
                JsonNode.Parse(active.ValueJson) is JsonObject prior && prior["finish"] is null)
            {
                if (!retry) return null;
                return prior["start"]!.DeepClone().AsObject();
            }
            if (content.SeasonAt(now) is not { } season || state["match"] is not JsonObject match ||
                (int?)match["season"] != season.Id) return null;
            var ids = account.Characters.Select(row => (int?)JsonNode.Parse(row.DetailsJson)?["gid"]).ToHashSet();
            if (!deck.Slots.Any(slot => slot.HeroGroup > 0) ||
                deck.Slots.Any(slot => slot.HeroGroup > 0 && !ids.Contains(slot.HeroGroup))) return null;

            var opponentRoster = match["opponent"]!.DeepClone().AsObject();
            var id = (long)match["id"]!;
            if (await store.FindAsync(id, cancel) is not { } peer || peer.Account.Generation != (int?)match["generation"]) return null;
            if (autoRun > 1 && content.AutoClearTickets > 0)
            {
                var ticket = account.Items.SingleOrDefault(item => item.ItemType == 301 && item.InstanceId == ticketSerial);
                if (ticket is null || ticket.Quantity < content.AutoClearTickets) return null;
                InventoryChanges.Consume(account, ticket, content.AutoClearTickets);
            }
            var playerPeer = await store.FindAsync(account.Id, cancel) ?? new WarzonePeer(account, null, null, null);
            var stats = ReadSeason(state, season.Id);
            stats["participated"] = true;
            var player = WarzoneService.ReadPlayer(account);
            player["defaultDeck"] = new JsonArray(deck.Slots.Select(slot => (JsonNode?)JsonValue.Create(slot.Save())).ToArray());
            player["teamBuffPreset"] = deck.TeamBuffPreset;
            long gameKey;
            do { gameKey = RandomNumberGenerator.GetInt32(1, int.MaxValue); }
            while (await runs.FindAsync(Key(gameKey), cancel) is not null);

            state["active"] = gameKey;
            state.Remove("match");
            Save(account, state);
            SavePlayer(account, player, stats, season.Id, now, gameKey);
            var playerRoster = snapshot(playerPeer, deck);
            var response = respond(account, gameKey, playerRoster, opponentRoster, now);
            var value = new JsonObject
            {
                [RunField] = season.Id, ["opponentId"] = id, ["opponentGeneration"] = match["generation"]!.DeepClone(),
                ["player"] = playerRoster.DeepClone(), ["opponent"] = opponentRoster.DeepClone(), ["start"] = response.DeepClone(),
            };
            if (autoRun > 0) value["autoRun"] = autoRun;
            runs.Add(new StoryRun { GameKey = Key(gameKey), StageId = content.StageId, ValueJson = value.ToJsonString() }, key);
            return response;
        }, token);

    public Task<JsonObject?> FinishAsync(AccountSession session, long? gameKey, IReadOnlyList<WarzoneCombatant> mine,
        IReadOnlyList<WarzoneCombatant> enemy, bool giveUp, string? fingerprint,
        Func<Account, WarzoneBattleResult, long, JsonObject> respond,
        CancellationToken token) => accounts.ExecuteWarzoneAsync<JsonObject>(session, async (account, runs, receipts, store, now, cancel) =>
        {
            var receipt = giveUp && fingerprint is not null ? "warzone:give-up:" + fingerprint : null;
            if (await Replay(receipts, receipt, cancel) is { } previous)
                return await ProjectAutoReplayAsync(account, previous, store, now, cancel);
            var state = State(account);
            var key = gameKey ?? (long?)state["active"];
            if (key is null || await runs.FindAsync(Key(key.Value), cancel) is not { } run ||
                JsonNode.Parse(run.ValueJson) is not JsonObject saved || (int?)saved[RunField] is not { } season) return null;
            if (saved["finish"] is JsonObject replay)
                return await ProjectAutoReplayAsync(account, replay.DeepClone().AsObject(), store, now, cancel);
            if (!giveUp && (!RosterMatches(saved["player"], mine) || !RosterMatches(saved["opponent"], enemy))) return null;
            if (await CloseDueSeasonsAsync(account, store, now, cancel)) state = State(account);
            var won = !giveUp && PlayerWins(mine, enemy);
            var stats = ReadSeason(state, season);
            var oldScore = (int)stats["score"]!;
            var score = Math.Clamp(oldScore + (won ? 25 : -20), 0, content.ScoreLimit);
            stats["score"] = score;
            var resultField = won ? "wins" : "losses";
            stats[resultField] = checked(((int?)stats[resultField] ?? 0) + 1);
            stats["streak"] = won ? checked(((int?)stats["streak"] ?? 0) + 1) : 0;
            var player = WarzoneService.ReadPlayer(account);
            Increment(player, won ? "twCount" : "tlCount");
            player["bbScore"] = Math.Max((int?)player["bbScore"] ?? 0, score);
            player["bwsCount"] = Math.Max((int?)player["bwsCount"] ?? 0, (int)stats["streak"]!);

            var rewards = new List<WarReward>();
            var items = new Dictionary<long, AccountItem>();
            var pass = 0;
            if (DayCount(stats, now) < content.DailyRewardCount)
            {
                var league = content.LeagueAt(score);
                var rows = content.Rewards.Where(row => row.EarnType == (won ? 7 : 8) &&
                    (row.Season == 0 || row.Season == season) && league >= row.Minimum && league <= row.Maximum);
                foreach (var row in rows)
                {
                    pass += row.PassPoints;
                    if (row.Items.Quantity <= 0) continue;
                    Grant(account, row.Items, rewards, items);
                }
                stats["points"] = checked(((int?)stats["points"] ?? 0) + pass);
                stats["rewardCount"] = DayCount(stats, now) + 1;
                stats["rewardDay"] = Day(now);
                player["tTrophy"] = checked(((int?)player["tTrophy"] ?? 0) +
                    rewards.Where(row => row.Type == 100 && row.Value == content.TokenId).Sum(row => row.Quantity));
            }

            if (!giveUp) DailyAchievementEvents.Record(account, DailyAchievementActivity.OtherworldPlayed);
            AppendHistory(state, "myHistory", saved["opponent"]!, won, oldScore, score, now);
            var peer = await store.FindAsync((long)saved["opponentId"]!, cancel);
            var defender = peer?.Account.Generation == (int?)saved["opponentGeneration"] ? peer?.Account : null;
            if (defender is not null) Defend(defender, saved["player"]!, season, won, now);
            if ((long?)state["active"] == key) state.Remove("active");
            Save(account, state);
            SavePlayer(account, player, stats, season, now, 0);

            var participants = (await store.WithWarzoneStateAsync(cancel)).ToDictionary(row => row.Id);
            participants[account.Id] = account;
            if (defender is not null) participants[defender.Id] = defender;
            var displaySeason = content.LobbySeasonAt(now)?.Id ?? (int?)player["sID"] ?? season;
            var placement = PlacementFor(participants.Values, displaySeason, account.Id);
            long? tickets = (int?)saved["autoRun"] > 0 ? ClearTickets(account) : null;
            var response = respond(account, new(score, score - oldScore, won, pass, rewards, items.Values.ToArray(), placement, tickets), now);
            saved["finish"] = response.DeepClone();
            run.ValueJson = saved.ToJsonString();
            return Remember(receipts, receipt, response);
        }, token);

    private static long ClearTickets(Account account) =>
        account.Items.FirstOrDefault(item => item.ItemType == 301)?.Quantity ?? 0;

    private async Task<JsonObject> ProjectAutoReplayAsync(Account account, JsonObject replay,
        IWarzonePeerStore store, long now, CancellationToken token)
    {
        if (replay["desc"] is not JsonObject desc || !desc.ContainsKey("clearTicketsLeft")) return replay;

        desc["clearTicketsLeft"] = ClearTickets(account);
        desc["ugi"] = CurrencyChanges.Project(account);
        var season = content.LobbySeasonAt(now)?.Id ?? 0;
        var player = DisplayPlayer(account, season, now);
        var participants = await store.WithWarzoneStateAsync(token);
        var placement = PlacementFor(participants.Where(peer => peer.Id != account.Id).Append(account),
            season > 0 ? season : (int?)player["sID"] ?? 0, account.Id);
        player["rank"] = placement.Rank;
        player["userCount"] = placement.Population;
        desc["wzInfo"] = player;
        if (PassInfo(account, season) is { } pass) desc["wzPassInfo"] = pass;
        else desc.Remove("wzPassInfo");
        if ((int?)desc["operateInfo"]?["seasonID"] != season) desc.Remove("operateInfo");

        if (desc["updateItemList"] is JsonArray items)
            foreach (var snapshot in items.OfType<JsonObject>())
                if ((long?)snapshot["isn"] is { } serial)
                    snapshot["qty"] = account.Items.FirstOrDefault(item => item.InstanceId == serial)?.Quantity ?? 0;
        return replay;
    }

    public WarzoneStanding[] Standings(IEnumerable<Account> peers, int season)
    {
        return peers.Select(account => (Account: account, State: FindSeason(State(account), season)))
            .Where(row => row.State is not null && ((int?)row.State["closed"]?["rank"] is { } rank
                ? rank > 0 : Plays(row.State) >= content.PlacementCount))
            .OrderByDescending(row => (int?)row.State!["closed"]?["score"] ?? (int)row.State["score"]!)
            .ThenBy(row => row.Account.Id).Select((row, index) =>
            {
                var closed = row.State!["closed"];
                return new WarzoneStanding(row.Account, (int?)closed?["score"] ?? (int)row.State["score"]!,
                    (int?)closed?["rank"] ?? index + 1, (int?)closed?["wins"] ?? (int?)row.State["wins"] ?? 0,
                    (int?)closed?["losses"] ?? (int?)row.State["losses"] ?? 0, (int?)closed?["population"]);
            }).ToArray();
    }

    public WarzonePlacement PlacementFor(IEnumerable<Account> peers, int season, long accountId)
    {
        var standings = Standings(peers, season);
        var own = standings.SingleOrDefault(row => row.Account.Id == accountId);
        return new(own?.Rank ?? 0, own?.FinalPopulation ?? standings.Length);
    }

    public static JsonArray History(Account account, bool defense) =>
        (State(account)[defense ? "opponentHistory" : "myHistory"]?.DeepClone() as JsonArray) ?? new();

    public static JsonObject? PassInfo(Account account, int season)
    {
        if (season <= 0) return null;
        var stats = FindSeason(State(account), season);
        return new() { ["passID"] = season, ["point"] = (int?)stats?["points"] ?? 0, ["rewardStep"] = stats?["claimed"]?.DeepClone() ?? new JsonArray() };
    }

    private void Defend(Account defender, JsonNode challenger, int season, bool attackerWon, long now)
    {
        var state = State(defender);
        var stats = FindSeason(state, season);
        var before = (int?)stats?["score"] ?? InitialScore;
        var after = before;
        if (stats is not null && Plays(stats) >= content.PlacementCount)
        {
            after = Math.Clamp(before + (attackerWon ? -20 : 25), 0, content.ScoreLimit);
            stats["score"] = after;
            var player = WarzoneService.ReadPlayer(defender);
            SavePlayer(defender, player, stats, season, now, (long?)state["active"] ?? 0);
        }
        AppendHistory(state, "opponentHistory", challenger, !attackerWon, before, after, now);
        Save(defender, state);
    }

    private static void AppendHistory(JsonObject state, string key, JsonNode other, bool won, int oldScore, int score, long now)
    {
        var list = state[key] as JsonArray ?? new JsonArray();
        var row = new JsonObject
        {
            ["uID"] = other["uID"]!.DeepClone(), ["nick"] = other["nick"]!.DeepClone(), ["rankScore"] = score,
            ["prevScore"] = oldScore, ["addScore"] = score - oldScore, ["isWin"] = won, ["fTime"] = now,
        };
        foreach (var field in new[] { "repIconId", "repHeroId", "aName", "wzBadge" })
            if (other[field] is { } value) row[field == "aName" ? "allianceName" : field] = value.DeepClone();
        list.Insert(0, row);
        if (list.Parent is null) state[key] = list;
    }

    private static bool RosterMatches(JsonNode? roster, IReadOnlyList<WarzoneCombatant> combatants)
    {
        if (roster?["wzDeck"] is not JsonArray saved) return false;
        var ids = saved.Select(row => WarzoneDeckSlot.Parse((string)row!)?.HeroGroup ?? 0).Where(id => id > 0).ToHashSet();
        return ids.Count > 0 && combatants.Select(row => row.Hero).Distinct().Count() == combatants.Count &&
            combatants.All(row => ids.Contains(row.Hero));
    }

    private static bool PlayerWins(IReadOnlyList<WarzoneCombatant> mine, IReadOnlyList<WarzoneCombatant> enemy)
    {
        var survivors = mine.Count(row => row.Health > 0).CompareTo(enemy.Count(row => row.Health > 0));
        return survivors != 0 ? survivors > 0 :
            mine.Sum(row => row.Health / row.MaximumHealth) > enemy.Sum(row => row.Health / row.MaximumHealth);
    }

    private static JsonObject PlayerFor(Account account, int season, long now, int rerolls)
    {
        var player = WarzoneService.ReadPlayer(account);
        var state = State(account);
        var stats = FindSeason(state, season);
        var savedSeason = (int?)player["sID"] ?? 0;
        if ((bool?)stats?["participated"] == true)
            ProjectPlayer(player, stats!, season, now, savedSeason == season ? (long?)state["active"] ?? 0 : 0);
        else if (season > savedSeason)
            PreviewSeason(player);
        if (season > 0) player["score"] ??= InitialScore;
        player["rCount"] = Math.Max(0, rerolls - 1);
        return player;
    }

    public static JsonObject DisplayPlayer(Account account, int season, long now)
    {
        var state = State(account);
        var match = state["match"];
        return PlayerFor(account, season, now, (int?)match?["season"] == season ? (int?)match["count"] ?? 0 : 0);
    }

    private static void SavePlayer(Account account, JsonObject player, JsonObject stats, int season, long now, long active)
    {
        if (((int?)player["sID"] ?? 0) <= season) ProjectPlayer(player, stats, season, now, active);
        AccountProgressFragments.Save(account, WarzoneService.PlayerField, player);
    }

    private static void ProjectPlayer(JsonObject player, JsonObject stats, int season, long now, long active)
    {
        if ((int?)player["sID"] != season)
        {
            player["rank"] = 0;
            player["userCount"] = 0;
        }
        player["sID"] = season;
        player["score"] = (int)stats["score"]!;
        player["wCount"] = (int?)stats["wins"] ?? 0;
        player["lCount"] = (int?)stats["losses"] ?? 0;
        player["wsCount"] = (int?)stats["streak"] ?? 0;
        player["trrCount"] = DayCount(stats, now);
        player["rCount"] = 0;
        player["prevGame"] = active > 0 ? 1 : 0;
        player["gameKey"] = active;
    }

    private static void PreviewSeason(JsonObject player)
    {
        player["score"] = InitialScore;
        foreach (var field in new[] { "wCount", "lCount", "wsCount", "trrCount", "rank", "userCount", "prevGame", "gameKey" })
            player[field] = 0;
    }

    private static JsonObject ReadSeason(JsonObject state, int season)
    {
        if (FindSeason(state, season) is { } existing) return existing;
        var seasons = state["seasons"] as JsonObject ?? new JsonObject();
        var stats = new JsonObject { ["score"] = InitialScore };
        seasons[Key(season)] = stats;
        if (seasons.Parent is null) state["seasons"] = seasons;
        return stats;
    }

    private static JsonObject? FindSeason(JsonObject state, int season) => state["seasons"]?[Key(season)] as JsonObject;
    private static int Plays(JsonObject stats) => ((int?)stats["wins"] ?? 0) + ((int?)stats["losses"] ?? 0);
    private static int Day(long now) => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(GameOffset).DateTime).DayNumber;
    private static int DayCount(JsonObject stats, long now) => (int?)stats["rewardDay"] == Day(now) ? (int?)stats["rewardCount"] ?? 0 : 0;
    private static JsonObject State(Account account) => AccountProgressFragments.Read(account, StateField) as JsonObject ?? new();
    private static void Save(Account account, JsonObject state) => AccountProgressFragments.Save(account, StateField, state);
    private static void Increment(JsonObject row, string field) => row[field] = checked(((int?)row[field] ?? 0) + 1);
    private static string Key(long id) => id.ToString(CultureInfo.InvariantCulture);
    private static async Task<JsonObject?> Replay(IHeroGrowthReceiptStore receipts, string? key, CancellationToken token) =>
        key is not null && await receipts.FindAsync(key, token) is { } saved ? JsonNode.Parse(saved.ValueJson)!.AsObject() : null;

    private static JsonObject Remember(IHeroGrowthReceiptStore receipts, string? key, JsonObject response)
    {
        if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
        return response;
    }
}
