using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Game.TeamBattleArena;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol.TeamBattleArena;

internal sealed class TeamBattleArenaRequests(TeamBattleArenaLineups lineups, TeamBattleArenaBattles battles,
    TeamBattleArenaContent content, AllianceContent alliance)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        switch (operation)
        {
            case "GetTeamBattleArenaInfo": return battles.ReadAsync(session, Info, token);
            case "SaveTeamBattleArenaDeck" when ParseChange(fields) is { } change:
                return lineups.SaveAsync(session, change, fingerprint, (lineup, now) => Saved(lineup, change, now), token);
            case "MatchingTeamBattleArena":
                return battles.MatchAsync(session, IsSet(fields.GetValueOrDefault("isRematch")), fingerprint, Match, token);
            case "StartTeamBattleArena" when Id(fields, "opponentUID", out var opponent):
                var runCount = 0;
                if (fields.ContainsKey("autoRunCount") && !Number(fields, "autoRunCount", out runCount))
                    return Task.FromResult<JsonObject?>(null);
                Id(fields, "autoRunClearTicketISN", out var ticket);
                return battles.StartAsync(session, new(opponent, runCount, ticket), fingerprint, Start, token);
            case "FinishTeamBattleArena" when Id(fields, "gameKey", out var key) && Number(fields, "finishType", out var result) &&
                result is 1 or 2 && Numeric(fields, "clearTime", out _) && Number(fields, "roundResult", out _):
                return battles.FinishAsync(session, key, result == 1, Finish, token);
            case "GetTeamBattleArenaRanking" when Number(fields, "league", out var league) && Number(fields, "page", out var page) &&
                Number(fields, "seasonNo", out var season):
                return battles.ReadAsync(session, (_, _, rankings, now) => Rankings(season == 0 ? rankings : [], league, page, now), token);
            case "GetTeamBattleArenaHistory": return battles.HistoryAsync(session, History, token);
            default: return Task.FromResult<JsonObject?>(null);
        }
    }

    public void WriteLogin(JsonObject desc, Account account, long now)
    {
        if (desc["userTeamBattleArenaInfo"] is not JsonObject info) return;
        WriteLineup(info, lineups.Project(account), includeEmpty: false);
        var player = battles.Player(account, now);
        if (player.Wins > 0 || player.Losses > 0 || player.PaidRematches > 0)
            WriteProgress(info, player);
    }

    private static TeamBattleArenaLineupChange? ParseChange(IReadOnlyDictionary<string, string> fields)
    {
        int[][]? teams = null;
        int[]? presets = null;
        int? hidden = null;
        if (fields.TryGetValue("deck", out var deck))
        {
            var parts = Decode(deck)?.Split('-');
            if (parts?.Length != TeamBattleArenaLineups.TeamCount) return null;
            teams = new int[parts.Length][];
            for (var index = 0; index < parts.Length; index++)
            {
                var row = ParseValues(parts[index], ',');
                if (row?.Length != TeamBattleArenaLineups.HeroesPerTeam) return null;
                teams[index] = row;
            }
        }
        if (fields.TryGetValue("teamBuffPreset", out var teamBuff))
        {
            if (ParseValues(Decode(teamBuff), '-') is not { } parsed) return null;
            presets = parsed;
        }
        if (fields.TryGetValue("hiddenDeckIdx", out var hiddenTeam))
        {
            if (!int.TryParse(hiddenTeam, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                return null;
            hidden = index;
        }
        return teams is null && presets is null && hidden is null ? null : new(teams, presets, hidden);
    }

    private JsonObject Info(Account account, TeamBattleArenaPlayer player, TeamBattleArenaRank[] rankings, long now)
    {
        var info = new JsonObject();
        WriteLineup(info, lineups.Project(account), includeEmpty: true);
        WriteProgress(info, player);
        return Reply(now, new()
        {
            ["teamBattleArenaInfo"] = info, ["score"] = player.Score, ["teamBattleArenaOpenYN"] = 1,
            ["rank"] = rankings.FirstOrDefault(row => row.Peer.Account.Id == account.Id)?.Rank ?? 0,
            ["totalUserInLeague"] = rankings.Count(row => row.Player.League == player.League),
        });
    }

    private JsonObject Match(Account account, TeamBattleArenaPeer[] peers, TeamBattleArenaPlayer player, long now) => Reply(now, new()
    {
        ["matchingList"] = new JsonArray(peers.Select(peer => (JsonNode)Roster(peer, battles.Player(peer.Account, now))).ToArray()),
        ["changeOpponentCount"] = player.PaidRematches, ["ugi"] = CurrencyChanges.Project(account),
    });

    private JsonObject Start(long gameKey, TeamBattleArenaPeer peer, TeamBattleArenaPlayer opponent, int runCount, long now) => Reply(now, new()
    {
        ["gameKey"] = gameKey, ["opponentData"] = Roster(peer, opponent), ["autoRunCount"] = runCount,
    });

    private JsonObject Roster(TeamBattleArenaPeer peer, TeamBattleArenaPlayer player) =>
        TeamBattleArenaOpponentResponses.Roster(peer, lineups.Project(peer.Account), player, content.CardGroup, alliance);

    private JsonObject Finish(Account account, TeamBattleArenaPlayer player, TeamBattleArenaSettlement settlement,
        TeamBattleArenaPlace place, long now)
    {
        var info = new JsonObject();
        WriteProgress(info, player);
        var itemIds = settlement.ItemSerials.ToHashSet();
        var items = account.Items.Where(item => itemIds.Contains(item.InstanceId)).Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray();
        var desc = new JsonObject
        {
            ["gameResult"] = settlement.Won ? 1 : 2, ["userScoreChange"] = settlement.ScoreChange,
            ["playScore"] = settlement.ScoreChange, ["score"] = player.Score, ["teamBattleArenaInfo"] = info,
            ["rank"] = place.Rank, ["totalUserInLeague"] = place.Total,
            ["attachedItemList"] = settlement.RewardQuantity > 0 ? RewardRows([new WarReward(100, content.TokenItem, settlement.RewardQuantity)]) : new JsonArray(),
            ["updateItemList"] = new JsonArray(items),
            ["historyNew"] = true,
        };
        if (settlement.Automated) desc["clearTicketsLeft"] = TeamBattleArenaBattles.ClearTicketsLeft(account);
        return Reply(now, desc);
    }

    private static JsonObject Rankings(TeamBattleArenaRank[] rankings, int league, int page, long now)
    {
        const int pageSize = 20;
        var rows = rankings.Where(row => row.Player.League == league).ToArray();
        var entries = (long)page * pageSize < rows.Length ? rows.Skip(page * pageSize).Take(pageSize) : [];
        return Reply(now, new()
        {
            ["ranking"] = new JsonArray(entries.Select(row => (JsonNode)TeamBattleArenaOpponentResponses.Rank(row)).ToArray()),
            ["totalUserCount"] = rows.Length,
        });
    }

    private static JsonObject History(TeamBattleArenaHistory[] matches, TeamBattleArenaHistory[] defenses, int count, long now) => Reply(now, new()
    {
        ["myHistory"] = new JsonArray(matches.Select(row => (JsonNode)HistoryRow(row)).ToArray()),
        ["opponentHistory"] = new JsonArray(defenses.Select(row => (JsonNode)HistoryRow(row)).ToArray()),
        ["totalUserCount"] = count,
    });

    private static JsonObject HistoryRow(TeamBattleArenaHistory entry)
    {
        var row = TeamBattleArenaOpponentResponses.Identity(entry.Opponent);
        row["rankScore"] = entry.Opponent.Score;
        row["isWin"] = entry.Won;
        row["addScore"] = entry.ScoreChange;
        row["fTime"] = entry.EndedAt;
        return row;
    }

    private static void WriteProgress(JsonObject info, TeamBattleArenaPlayer player)
    {
        info["score"] = player.Score;
        info["bestScore"] = player.BestScore;
        info["leagueID"] = player.League;
        info["bestLeague"] = player.League;
        info["changeOpponentCount"] = player.PaidRematches;
        info["todayPlayCount"] = player.TodayPlays;
        info["winCount"] = player.Wins;
        info["totalWinCount"] = player.Wins;
        info["loseCount"] = player.Losses;
        info["totalLoseCount"] = player.Losses;
        info["wsCount"] = player.Streak;
        info["bestWs"] = player.BestStreak;
    }

    private static void WriteLineup(JsonObject info, TeamBattleArenaLineup lineup, bool includeEmpty)
    {
        if (includeEmpty || lineup.Teams.Length > 0)
        {
            info["deckInfo"] = new JsonArray(lineup.Teams.Select((heroIds, index) => (JsonNode)new JsonObject
            {
                ["deckNo"] = index + 1,
                ["heroList"] = Numbers(heroIds),
            }).ToArray());
        }
        if (includeEmpty || lineup.Presets.Length > 0)
        {
            info["teamBuffPreset"] = new JsonArray(lineup.Presets.Select((preset, index) => (JsonNode)new JsonObject
            {
                ["deckNo"] = index + 1,
                ["presetNo"] = preset,
            }).ToArray());
        }
        if (lineup.HiddenTeam is { } hidden) info["hiddenDeckIdx"] = hidden;
    }

    private static JsonObject Saved(TeamBattleArenaLineup lineup, TeamBattleArenaLineupChange change, long now)
    {
        var desc = new JsonObject();
        if (change.Teams is not null)
            desc["deckSettingInfo"] = TeamBattleArenaOpponentResponses.EncodeDeck(lineup);
        if (change.HiddenTeam is { } hidden) desc["playData"] = new JsonObject { ["hiddenDeckIdx"] = hidden };
        return Reply(now, desc);
    }

    private static JsonArray Numbers(IEnumerable<int> ids) =>
        new(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());

    private static int[]? ParseValues(string? text, char separator)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var parts = text.Split(separator);
        var values = new int[parts.Length];
        for (var index = 0; index < parts.Length; index++)
            if (!int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out values[index]))
                return null;
        return values;
    }

    private static string? Decode(string value)
    {
        try { return Encoding.ASCII.GetString(Convert.FromBase64String(value)); }
        catch (FormatException) { return null; }
    }

    private static bool Id(IReadOnlyDictionary<string, string> fields, string key, out long value) =>
        long.TryParse(fields.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static bool Numeric(IReadOnlyDictionary<string, string> fields, string key, out int value) =>
        int.TryParse(fields.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
}
