using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.TeamBattleArena;

public sealed record TeamBattleArenaPlayer(int Score, int BestScore, int League, int TodayPlays, int PaidRematches,
    int Wins, int Losses, int Streak, int BestStreak);
public sealed record TeamBattleArenaRank(TeamBattleArenaPeer Peer, TeamBattleArenaPlayer Player, int Rank);
public sealed record TeamBattleArenaIdentity(long Id, string Name, int? IconId, long? HeroId, string? AllianceName, int Score);
public sealed record TeamBattleArenaHistory(TeamBattleArenaIdentity Opponent, long EndedAt, bool Won, int ScoreChange);
public sealed record TeamBattleArenaStart(long OpponentId, int AutoRunCount, long ClearTicketSerial);
public sealed record TeamBattleArenaSettlement(bool Won, int ScoreChange, int RewardQuantity, long[] ItemSerials, bool Automated = false);
public sealed record TeamBattleArenaPlace(int Rank, int Total);

public sealed class TeamBattleArenaBattles(ITeamBattleArenaAccountStore accounts, TeamBattleArenaLineups lineups,
    TeamBattleArenaContent content, RewardInventory inventory)
{
    public const string ProgressField = "teamBattleArenaPlay";
    private const int WinPoint = 25;
    private const int LossPoint = -20;
    private const int WinReward = 100;
    private const int LossReward = 50;
    private const int ClearTicketType = 301;

    public TeamBattleArenaPlayer Player(Account account, long now) => Player(Read(account), now);

    public Task<JsonObject?> ReadAsync(AccountSession session,
        Func<Account, TeamBattleArenaPlayer, TeamBattleArenaRank[], long, JsonObject> respond, CancellationToken token) =>
        accounts.ReadTeamBattleArenaAsync<JsonObject>(session, async (account, directory, now, cancel) =>
            respond(account, Player(account, now), await RankingsAsync(directory, now, cancel), now), token);

    public Task<JsonObject?> HistoryAsync(AccountSession session,
        Func<TeamBattleArenaHistory[], TeamBattleArenaHistory[], int, long, JsonObject> respond, CancellationToken token) =>
        accounts.ReadTeamBattleArenaAsync<JsonObject>(session, async (account, directory, now, cancel) =>
        {
            var progress = Read(account);
            var rankings = await RankingsAsync(directory, now, cancel);
            var league = Player(progress, now).League;
            return respond(History(progress, "attacks"), History(progress, "defenses"),
                rankings.Count(row => row.Player.League == league), now);
        }, token);

    public Task<JsonObject?> MatchAsync(AccountSession session, bool rematch, string? fingerprint,
        Func<Account, TeamBattleArenaPeer[], TeamBattleArenaPlayer, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteTeamBattleArenaAsync<JsonObject>(session, async (account, directory, receipts, now, cancel) =>
        {
            var receiptKey = RequestKey("match", fingerprint);
            var progress = Read(account);
            var player = Player(progress, now);
            var previousMatches = ReadMatches(progress);
            if (receiptKey is not null && await receipts.FindAsync(receiptKey, cancel) is not null)
                return respond(account, await MatchedPeersAsync(directory, previousMatches, cancel), player, now);

            var previous = previousMatches.Select(row => row.Id).ToHashSet();
            var players = await directory.PlayersAsync(cancel);
            var candidates = players.Where(peer => peer.Account.Id != account.Id && HasTeam(peer.Account))
                .OrderBy(peer => rematch && previous.Contains(peer.Account.Id))
                .ThenBy(peer => Math.Abs((long)Player(peer.Account, now).Score - player.Score))
                .ThenBy(peer => peer.Account.Id).Take(content.MatchCount)
                .Select(peer => new LocalOpponent(peer.Account.Id, peer.Account.Generation)).ToArray();
            var ready = await MatchedPeersAsync(directory, candidates, cancel);
            var paid = rematch ? player.PaidRematches : 0;
            if (rematch && ready.Length != 0)
            {
                CurrencyChanges.Spend(account, "gcoin", content.RematchPrice(paid));
                paid = checked(paid + 1);
            }

            progress["paidRematches"] = paid;
            progress["matches"] = JsonSerializer.SerializeToNode(ready.Select(peer =>
                new LocalOpponent(peer.Account.Id, peer.Account.Generation)).ToArray());
            AccountProgressFragments.Save(account, ProgressField, progress);
            if (receiptKey is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = receiptKey, ValueJson = "{}" });
            return respond(account, ready, player with { PaidRematches = paid }, now);
        }, token);

    public Task<JsonObject?> StartAsync(AccountSession session, TeamBattleArenaStart start, string? fingerprint,
        Func<long, TeamBattleArenaPeer, TeamBattleArenaPlayer, int, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteTeamBattleArenaAsync<JsonObject>(session, async (account, directory, receipts, now, cancel) =>
        {
            var receiptKey = RequestKey("start", fingerprint);
            if (await PreviousAsync(receipts, receiptKey, cancel) is { } replay) return replay;
            var progress = Read(account);
            var match = ReadMatches(progress).SingleOrDefault(row => row.Id == start.OpponentId);
            if (match is null || !HasTeam(account) ||
                await directory.OpponentAsync(match.Id, match.Generation, cancel) is not { } opponent || !HasTeam(opponent.Account))
                return null;

            var opponentPlayer = Player(opponent.Account, now);
            if (start.AutoRunCount > 0 && progress["activeRun"]?.Deserialize<ActiveRun>() is { } active &&
                active.AutoRunCount == start.AutoRunCount && active.ClearTicketSerial == start.ClearTicketSerial &&
                active.Opponent.Id == match.Id && active.OpponentGeneration == match.Generation)
            {
                var current = respond(active.Key, opponent, opponentPlayer, active.AutoRunCount, now);
                SaveReceipt(receipts, receiptKey, current);
                return current;
            }

            if (start.AutoRunCount > 1)
            {
                var ticket = account.Items.SingleOrDefault(row =>
                    row.InstanceId == start.ClearTicketSerial && row.ItemType == ClearTicketType);
                if (ticket is null || ticket.Quantity < content.AutoClearTickets) return null;
                InventoryChanges.Consume(account, ticket, content.AutoClearTickets);
            }

            var key = checked(((long?)progress["lastGameKey"] ?? 0) + 1);
            progress["lastGameKey"] = key;
            progress["activeRun"] = JsonSerializer.SerializeToNode(new ActiveRun(key, match.Generation,
                Identity(opponent.Account, opponent.AllianceName, opponentPlayer.Score), start.AutoRunCount, start.ClearTicketSerial));
            AccountProgressFragments.Save(account, ProgressField, progress);
            var result = respond(key, opponent, opponentPlayer, start.AutoRunCount, now);
            SaveReceipt(receipts, receiptKey, result);
            return result;
        }, token);

    public Task<JsonObject?> FinishAsync(AccountSession session, long gameKey, bool won,
        Func<Account, TeamBattleArenaPlayer, TeamBattleArenaSettlement, TeamBattleArenaPlace, long, JsonObject> respond,
        CancellationToken token) =>
        accounts.ExecuteTeamBattleArenaAsync<JsonObject>(session, async (account, directory, receipts, now, cancel) =>
        {
            var receiptKey = $"teamBattleArena:finished:{gameKey}";
            var progress = Read(account);
            var player = Player(progress, now);
            if (await receipts.FindAsync(receiptKey, cancel) is { } replay)
                return respond(account, player, JsonSerializer.Deserialize<TeamBattleArenaSettlement>(replay.ValueJson)!,
                    await PlaceAsync(directory, account.Id, player, now, cancel), now);
            if (progress["activeRun"]?.Deserialize<ActiveRun>() is not { } active || active.Key != gameKey)
                return null;

            var delta = won ? WinPoint : LossPoint;
            var quantity = player.TodayPlays < content.RewardedPlays ? won ? WinReward : LossReward : 0;
            var items = quantity == 0 ? [] : inventory.GrantFixed(account, 100, content.TokenItem, quantity);
            var newScore = checked(player.Score + delta);
            var streak = won ? checked(player.Streak + 1) : 0;
            progress["score"] = newScore;
            progress["bestScore"] = Math.Max(player.BestScore, newScore);
            progress["wins"] = checked(player.Wins + (won ? 1 : 0));
            progress["losses"] = checked(player.Losses + (won ? 0 : 1));
            progress["streak"] = streak;
            progress["bestStreak"] = Math.Max(player.BestStreak, streak);
            progress["day"] = ShopService.ResetDay(now);
            progress["plays"] = checked(player.TodayPlays + 1);
            progress["paidRematches"] = 0;
            progress.Remove("activeRun");
            progress.Remove("matches");
            Append(progress, "attacks", new(active.Opponent, now, won, delta));
            AccountProgressFragments.Save(account, ProgressField, progress);
            DailyAchievementEvents.Record(account, DailyAchievementActivity.TeamBattleArenaPlayed);
            if (won) AchievementEvent.Record(account, AchievementActivity.TeamBattleArenaWon);

            if (await directory.DefenderAsync(active.Opponent.Id, active.OpponentGeneration, cancel) is { } defender)
            {
                var defending = Read(defender);
                Append(defending, "defenses", new(Identity(account, null, player.Score), now, !won, 0));
                AccountProgressFragments.Save(defender, ProgressField, defending);
            }

            var result = new TeamBattleArenaSettlement(won, delta, quantity, items.Select(item => item.InstanceId).ToArray(),
                active.AutoRunCount > 0);
            receipts.Add(new HeroGrowthReceipt { RequestKey = receiptKey, ValueJson = JsonSerializer.Serialize(result) });
            var updated = Player(progress, now);
            return respond(account, updated, result, await PlaceAsync(directory, account.Id, updated, now, cancel), now);
        }, token);

    public static long ClearTicketsLeft(Account account) =>
        account.Items.Where(item => item.ItemType == ClearTicketType).MinBy(item => item.InstanceId)?.Quantity ?? 0;

    private static LocalOpponent[] ReadMatches(JsonObject progress) => progress["matches"]?.Deserialize<LocalOpponent[]>() ?? [];

    private async Task<TeamBattleArenaPeer[]> MatchedPeersAsync(ITeamBattleArenaDirectory directory,
        IEnumerable<LocalOpponent> matches, CancellationToken token)
    {
        var peers = new List<TeamBattleArenaPeer>();
        foreach (var match in matches)
            if (await directory.OpponentAsync(match.Id, match.Generation, token) is { } opponent && HasTeam(opponent.Account))
                peers.Add(opponent);
        return peers.ToArray();
    }

    private bool HasTeam(Account account) => lineups.Project(account).Teams.Any(row => row.Any(group => group > 0));

    private async Task<TeamBattleArenaRank[]> RankingsAsync(ITeamBattleArenaDirectory directory, long now, CancellationToken token) =>
        (await directory.PlayersAsync(token)).Select(peer => (Peer: peer, Player: Player(peer.Account, now)))
            .Where(row => row.Player.Wins > 0 || row.Player.Losses > 0).GroupBy(row => row.Player.League)
            .SelectMany(group => group.OrderByDescending(row => row.Player.Score).ThenBy(row => row.Peer.Account.Id)
                .Select((row, index) => new TeamBattleArenaRank(row.Peer, row.Player, index + 1))).ToArray();

    private async Task<TeamBattleArenaPlace> PlaceAsync(ITeamBattleArenaDirectory directory, long accountId,
        TeamBattleArenaPlayer updated, long now, CancellationToken token)
    {
        var ahead = 0;
        var total = 1;
        foreach (var opponent in await RankingsAsync(directory, now, token))
        {
            if (opponent.Peer.Account.Id == accountId || opponent.Player.League != updated.League) continue;
            total++;
            if (opponent.Player.Score > updated.Score ||
                opponent.Player.Score == updated.Score && opponent.Peer.Account.Id < accountId)
                ahead++;
        }
        return new(ahead + 1, total);
    }

    public static TeamBattleArenaIdentity Identity(Account account, string? allianceName, int score)
    {
        var info = AccountProgressFragments.Read(account, "accountInfo");
        return new(account.Id, PlayerProfile.Nickname(account), (int?)info?["repIconId"], (long?)info?["repHeroId"], allianceName, score);
    }

    private static JsonObject Read(Account account) => AccountProgressFragments.Read(account, ProgressField)?.AsObject() ?? new();

    private TeamBattleArenaPlayer Player(JsonObject progress, long now) => new(
        (int?)progress["score"] ?? content.InitialScore, (int?)progress["bestScore"] ?? content.InitialScore,
        (int?)progress["league"] ?? content.InitialLeague,
        (long?)progress["day"] == ShopService.ResetDay(now) ? (int?)progress["plays"] ?? 0 : 0,
        (int?)progress["paidRematches"] ?? 0, (int?)progress["wins"] ?? 0, (int?)progress["losses"] ?? 0,
        (int?)progress["streak"] ?? 0, (int?)progress["bestStreak"] ?? 0);

    private static TeamBattleArenaHistory[] History(JsonObject state, string field) =>
        (state[field]?.Deserialize<TeamBattleArenaHistory[]>() ?? []).Reverse().ToArray();

    private static void Append(JsonObject state, string field, TeamBattleArenaHistory row)
    {
        if (state[field] is not JsonArray array) state[field] = array = new JsonArray();
        array.Add(JsonSerializer.SerializeToNode(row));
    }

    private static string? RequestKey(string action, string? fingerprint) =>
        fingerprint is null ? null : $"teamBattleArena:{action}:{fingerprint}";

    private static async Task<JsonObject?> PreviousAsync(IHeroGrowthReceiptStore receipts, string? key, CancellationToken token) =>
        key is not null && await receipts.FindAsync(key, token) is { } previous ? JsonNode.Parse(previous.ValueJson)?.AsObject() : null;

    private static void SaveReceipt(IHeroGrowthReceiptStore receipts, string? key, JsonObject reply)
    {
        if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = reply.ToJsonString() });
    }

    private sealed record LocalOpponent(long Id, int Generation);
    private sealed record ActiveRun(long Key, int OpponentGeneration, TeamBattleArenaIdentity Opponent,
        int AutoRunCount = 0, long ClearTicketSerial = 0);
}
