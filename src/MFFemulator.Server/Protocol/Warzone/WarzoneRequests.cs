using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Warzone;
using MFFemulator.Infrastructure.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol.Warzone;

internal sealed class WarzoneRequests(AccountAdministration accounts, WarzoneService warzone, WarzoneContent content,
    AllianceContent allianceContent, WarzoneBattleService battles)
{
    public async Task<JsonObject?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> fields, long now, CancellationToken cancellationToken)
    {
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        if (operation == "SaveWarZoneDeck")
        {
            if (!Number(fields, "teamBuffPreset", out var preset) || DecodeDeck(fields.GetValueOrDefault("deckInfo"), preset) is not { } deck)
                return null;
            return await warzone.SaveDeckAsync(session, deck, fingerprint,
                (updated, moment) => Reply(moment, new()
                {
                    ["deckInfo"] = DeckRows(updated), ["teamBuffPreset"] = updated.TeamBuffPreset,
                }), cancellationToken);
        }
        if (operation == "MatchingWarZone")
            return await battles.MatchAsync(session, IsSet(fields.GetValueOrDefault("isRematch")), fingerprint, SnapshotOpponent,
                (account, player, opponent, moment) => Reply(moment, new()
                {
                    ["wzInfo"] = player, ["opponent"] = opponent, ["ugi"] = CurrencyChanges.Project(account),
                }), cancellationToken);
        if (operation == "StartWarZone")
        {
            if (!Number(fields, "teamBuffPreset", out var preset) ||
                DecodeDeck(fields.GetValueOrDefault("deckInfo"), preset) is not { } deck) return null;
            Number(fields, "autoRunCount", out var auto);
            long.TryParse(fields.GetValueOrDefault("autoRunClearTicketISN"), NumberStyles.None, CultureInfo.InvariantCulture, out var ticketSerial);
            return await battles.StartAsync(session, deck, IsSet(fields.GetValueOrDefault("isRematch")), fingerprint,
                (peer, current) => WarzoneRosterResponses.BattleRoster(peer, content.CardGroup, allianceContent, current),
                (_, gameKey, player, opponent, moment) => Reply(moment, new()
                {
                    ["gameKey"] = gameKey, ["playerData"] = player, ["opponentData"] = opponent, ["expList"] = new JsonArray(),
                }), cancellationToken, auto, ticketSerial);
        }
        if (operation == "FinishWarZone")
        {
            if (!long.TryParse(fields.GetValueOrDefault("gameKey"), NumberStyles.None, CultureInfo.InvariantCulture, out var gameKey) ||
                DecodeCombatants(fields.GetValueOrDefault("myHeroInfo")) is not { } mine ||
                DecodeCombatants(fields.GetValueOrDefault("opponentHeroInfo")) is not { } enemy) return null;
            return await battles.FinishAsync(session, gameKey, mine, enemy, false, fingerprint, Finish, cancellationToken);
        }
        if (operation == "GiveUpWarZone")
            return await battles.FinishAsync(session, null, [], [], true, fingerprint, Finish, cancellationToken);
        if (operation is "GetWarZonePassReward" or "GetWarZonePassRewardAll")
        {
            int? step = null;
            if (operation == "GetWarZonePassReward")
            {
                if (!Number(fields, "step", out var requested)) return null;
                step = requested;
            }
            return await battles.ClaimAsync(session, step, fingerprint, Claim, cancellationToken);
        }
        if (operation == "GetWarZoneRankingList")
        {
            if (!Number(fields, "seasonID", out var season) || !Number(fields, "page", out var page)) return null;
            await battles.CloseSeasonsAsync(session, now, cancellationToken);
            if (await accounts.ReadWarzoneParticipantsAsync(session, cancellationToken) is not { } players) return null;
            const int pageSize = 20;
            var standings = battles.Standings(players, season);
            var from = (long)Math.Max(0, page - 1) * pageSize;
            var rows = from < standings.Length ? standings.Skip((int)from).Take(pageSize) : [];
            return Reply(now, new()
            {
                ["wzRanking"] = new JsonArray(rows.Select(row => (JsonNode)Rank(row, row.FinalPopulation ?? standings.Length)).ToArray()),
            });
        }
        if (operation is "GetWarZoneFriendOpponentList" or "GetWarZoneAllianceOpponentList")
        {
            var alliance = operation == "GetWarZoneAllianceOpponentList";
            var peers = await accounts.ReadWarzonePeersAsync(session, alliance, cancellationToken);
            return peers is null ? null : Reply(now, new()
            {
                [alliance ? "allianceMemberList" : "buddyList"] =
                    new JsonArray(peers.Select(peer => (JsonNode)WarzoneRosterResponses.Summary(peer)).ToArray()),
            });
        }
        if (operation is "GetWarZoneOpponentInfo" or "GetWarZoneFriendlyMatchInfo")
        {
            if (!long.TryParse(fields.GetValueOrDefault("opponentUID"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                return null;
            if (operation == "GetWarZoneOpponentInfo")
            {
                var peer = await accounts.ReadWarzoneOpponentAsync(session, id, cancellationToken);
                return peer is null ? null : Reply(now, new() { ["opponentInfo"] = WarzoneRosterResponses.Opponent(peer) });
            }
            if (!Number(fields, "seasonID", out _)) return null;
            var match = await accounts.ReadWarzoneFriendlyMatchAsync(session, id, cancellationToken);
            return match is null ? null : Reply(now, new()
            {
                ["playerData"] = WarzoneRosterResponses.BattleRoster(match.Player, content.CardGroup, allianceContent),
                ["opponentData"] = WarzoneRosterResponses.BattleRoster(match.Opponent, content.CardGroup, allianceContent),
            });
        }
        if (operation == "GetWarZoneInfo") await battles.CloseSeasonsAsync(session, now, cancellationToken);
        if (await accounts.LoadGameAccountAsync(session, cancellationToken) is not { } account) return null;
        if (operation == "GetWarZoneBattleHistory") return Reply(now, new()
        {
            ["myHistory"] = WarzoneBattleService.History(account, false), ["opponentHistory"] = WarzoneBattleService.History(account, true),
        });
        if (operation == "GetWarZoneGoodsList") return ShopResponses.WarzoneGoods(account, now);
        if (operation != "GetWarZoneInfo") return null;
        var lobby = warzone.Lobby(account, now);
        if (lobby.Season is { } seasonInfo && await accounts.ReadWarzoneParticipantsAsync(session, cancellationToken) is { } rankedPlayers)
        {
            WritePlacement(lobby.Player, battles.PlacementFor(rankedPlayers, seasonInfo.Id, account.Id));
        }
        var desc = new JsonObject { ["ugi"] = CurrencyChanges.Project(account), ["warZoneOpenYN"] = lobby.Season is null ? 0 : 1 };
        WriteLobby(desc, lobby);
        return Reply(now, desc);
    }

    internal static void WriteLobby(JsonObject desc, WarzoneLobby lobby)
    {
        desc["wzInfo"] = lobby.Player;
        desc["wzBadge"] = WarzoneRosterResponses.Badge(lobby.Player);
        if (lobby.Pass is { } pass) desc["wzPassInfo"] = pass;
        if (lobby.Season is not { } season) return;
        var operation = new JsonObject
        {
            ["seasonID"] = season.Id, ["fieldID"] = season.Field, ["startTime"] = season.StartsAt,
            ["endTime"] = season.EndsAt, ["prevSeasonUser"] = 0,
            ["warZoneBanList"] = new JsonArray(),
        };
        if (season.RankCalculationSeconds is { } duration) operation["rankCalculateTime"] = duration;
        desc["operateInfo"] = operation;
    }

    private JsonObject SnapshotOpponent(WarzonePeer peer)
    {
        var result = WarzoneRosterResponses.BattleRoster(peer, content.CardGroup, allianceContent);
        foreach (var field in WarzoneRosterResponses.Opponent(peer))
            if (!result.ContainsKey(field.Key)) result[field.Key] = field.Value?.DeepClone();
        return result;
    }

    private JsonObject Finish(Account account, WarzoneBattleResult result, long now)
    {
        var desc = new JsonObject
        {
            ["isWin"] = result.Won ? 1 : 0, ["addScore"] = result.ScoreChange, ["addPassPoint"] = result.PassPoints,
            ["historyNew"] = true, ["ugi"] = CurrencyChanges.Project(account), ["isSendMail"] = 0,
            ["attachedItemList"] = RewardRows(result.Awards), ["updateItemList"] = ItemRows(result.Items),
        };
        if (result.ClearTicketsLeft is { } tickets) desc["clearTicketsLeft"] = tickets;
        var lobby = warzone.Lobby(account, now);
        WritePlacement(lobby.Player, result.Placement);
        WriteLobby(desc, lobby);
        return Reply(now, desc);
    }

    private static void WritePlacement(JsonObject player, WarzonePlacement placement)
    {
        player["rank"] = placement.Rank;
        player["userCount"] = placement.Population;
    }

    private static JsonObject Claim(Account account, WarzonePassClaim claim, long now) => Reply(now, new()
    {
        ["wzPassInfo"] = claim.Pass, ["attachedItemList"] = RewardRows(claim.Awards),
        ["updateItemList"] = ItemRows(claim.Items), ["isSendMail"] = claim.Mailed ? 1 : 0, ["ugi"] = CurrencyChanges.Project(account),
    });

    private static JsonArray ItemRows(IEnumerable<AccountItem> items) =>
        new(items.Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray());

    private static JsonObject Rank(WarzoneStanding standing, int count)
    {
        var row = WarzoneRosterResponses.Identity(standing.Account);
        var saved = WarzoneService.SavedPlayer(standing.Account);
        foreach (var field in new[] { "wsCount", "twCount", "tlCount", "bbScore", "bwsCount", "tTrophy", "prevRank", "prevScore", "bTime" })
            if (saved?[field] is { } value) row[field] = value.DeepClone();
        row["score"] = standing.Score;
        row["rank"] = standing.Rank;
        row["userCount"] = count;
        row["wCount"] = standing.Wins;
        row["lCount"] = standing.Losses;
        return row;
    }

    private static WarzoneCombatant[]? DecodeCombatants(string? encoded)
    {
        if (encoded is null) return null;
        string text;
        try { text = Encoding.UTF8.GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return null; }
        var result = new List<WarzoneCombatant>();
        foreach (var value in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = value.Split('-', 3);
            if (fields.Length != 3 || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hero) ||
                !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var maximum) || maximum <= 0 ||
                !double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var hp) || !double.IsFinite(hp))
                return null;
            result.Add(new(hero, maximum, Math.Clamp(hp, 0, maximum)));
        }
        return result.ToArray();
    }

    private static JsonArray DeckRows(WarzoneDeck deck) =>
        new(deck.Slots.Select(row => (JsonNode?)JsonValue.Create(row.Save())).ToArray());

    private static WarzoneDeck? DecodeDeck(string? encoded, int preset)
    {
        if (encoded is null) return null;
        try
        {
            var serialized = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            var rows = serialized.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(WarzoneDeckSlot.Parse).ToArray();
            return rows.Any(row => row is null) ? null : new(rows.OfType<WarzoneDeckSlot>().ToArray(), preset);
        }
        catch (FormatException) { return null; }
    }
}
