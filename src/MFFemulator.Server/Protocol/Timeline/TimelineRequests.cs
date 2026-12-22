using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Timeline;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol.Timeline;

internal sealed class TimelineRequests(ITimelineAccountStore store, TimelineState state, TimelineContent content,
    TimelineBattleService battles, TimelineOpponentCatalog offline, TimelineWeeks weeks)
{
    private const int RankPageSize = 20;

    public Task<object?> CloseWeekAsync(AccountSession session, CancellationToken token) => weeks.CloseAsync(session, token);

    public async Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        if (operation is "GetArenaInfo" or "GetArenaRankList" or "RenewalMatchingArena" or "RenewalStartArena" or "RenewalFinishArena")
            if (await weeks.CloseAsync(session, token) is null) return null;
        return await RouteAsync(session, operation, fields, token);
    }

    private Task<JsonObject?> RouteAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token) => operation switch
    {
        "GetArenaInfo" => store.ReadTimelineAsync<JsonObject>(session, InfoAsync, token),
        "GetArenaRankList" when Number(fields, "leagueID", out var league) && state.HasLeague(league) &&
            Number(fields, "page", out var page) => store.ReadTimelineAsync<JsonObject>(session,
                (_, directory, now, ct) => LeagueRankAsync(directory, league, page, IsSet(fields.GetValueOrDefault("prevWeek")), now, ct), token),
        "GetArenaOpponentInfo" when long.TryParse(fields.GetValueOrDefault("opponentUID"), NumberStyles.None,
            CultureInfo.InvariantCulture, out var id) && id > 0 && Number(fields, "summary", out var summary) &&
            Number(fields, "leagueID", out var opponentLeague) => store.ReadTimelineAsync<JsonObject>(session,
                (_, directory, now, ct) => OpponentAsync(directory, id, opponentLeague, summary == 1, now, ct), token),
        "GetArenaHistory" => store.ReadTimelineAsync<JsonObject>(session, (account, _, now, _) => Task.FromResult<JsonObject?>(
            Reply(now, History(account))), token),
        "GetArenaCheerHistory" => store.ReadTimelineAsync<JsonObject>(session, (account, _, now, _) => Task.FromResult<JsonObject?>(
            Reply(now, new() { ["cheerUpHistory"] = HistoryRows(account, "cheerUpHistory") })), token),
        "ArenaBuffShopGetInfo" => store.ReadTimelineAsync<JsonObject>(session, (account, _, now, _) => Task.FromResult<JsonObject?>(
            Reply(now, BuffShop(account))), token),
        "GetArenaBuffPoint" => store.ReadTimelineAsync<JsonObject>(session, (_, directory, now, ct) =>
            BuffPointAsync(directory, now, ct), token),
        "GetArenaBuddyRankList" or "GetArenaAllianceRankList" => store.ReadTimelineAsync<JsonObject>(session,
            (account, directory, now, ct) => SocialRankAsync(account.Id, directory, operation == "GetArenaBuddyRankList", now, ct), token),
        "RenewalMatchingArena" when Number(fields, "isFree", out var free) && Number(fields, "currentDeckNo", out var matchDeck) &&
            Number(fields, "startIndex", out var matchStart) => battles.MatchAsync(session, free != 0, matchDeck, matchStart,
                ReceiptKey(fields), (player, roster) => TimelineRosterResponses.Opponent(player, roster, state, content, full: true), Matched, token),
        "RenewalStartArena" when Number(fields, "currentDeckNo", out var startDeck) && Number(fields, "startIndex", out var startSlot) =>
            battles.StartAsync(session, startDeck, startSlot, ReceiptKey(fields), Started, token),
        "RenewalFinishArena" when long.TryParse(fields.GetValueOrDefault("gameKey"), NumberStyles.None, CultureInfo.InvariantCulture,
                out var gameKey) && Number(fields, "gameResult", out var result) && result is 1 or 2 =>
            battles.FinishAsync(session, gameKey, result, IsSet(fields.GetValueOrDefault("isAllKill")), Finished, token),
        "RechargeArenaKey" when Number(fields, "type", out _) => battles.RechargeAsync(session, ReceiptKey(fields), Recharged, token),
        _ => Task.FromResult<JsonObject?>(null),
    };

    private async Task<JsonObject?> BuffPointAsync(ITimelineDirectory directory, long now, CancellationToken token)
    {
        var items = await directory.InventoryRowsAsync(content.BuffPointItem, token);
        return Reply(now, new()
        {
            ["buffPoint"] = items.Sum(item => item.Quantity),
            ["updateItemList"] = new JsonArray(items.Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray()),
        });
    }

    private static JsonObject BuffShop(Account account)
    {
        var saved = TimelineState.Saved(account)?["buffShop"] as JsonObject;
        var desc = new JsonObject { ["buffShopList"] = (saved?["buffShopList"] as JsonArray)?.DeepClone() ?? new JsonArray() };
        foreach (var field in new[] { "shopLevel", "resetCount" })
            if (saved?[field] is { } value) desc[field] = value.DeepClone();
        return desc;
    }

    private static JsonNode HistoryRows(Account account, string field) =>
        (TimelineState.Saved(account)?[field] as JsonArray)?.DeepClone() ?? new JsonArray();

    private async Task<JsonObject?> InfoAsync(Account account, ITimelineDirectory directory, long now, CancellationToken token)
    {
        var league = state.Rankings(await directory.RankedPlayersAsync(token), state.League(account), previousWeek: false);
        var resources = CurrencyChanges.Project(account);
        return Reply(now, new()
        {
            ["arenaInfo"] = state.ProjectArena(account, now),
            ["arenaRank"] = state.ProjectRank(account, league, now),
            ["energy"] = resources["ge"]?.DeepClone(),
            ["maxEnergy"] = resources["gmaxE"]?.DeepClone(),
            ["energyChargeTime"] = resources["geCTime"]?.DeepClone(),
            ["ugi"] = resources,
            ["nslc"] = new JsonArray(),
        });
    }

    private JsonObject Recharged(Account account, long now)
    {
        var arena = state.ProjectArena(account, now);
        return Reply(now, new()
        {
            ["arenaLife"] = arena["arenaLife"]?.DeepClone(), ["dailyRechargeCnt"] = arena["dailyRechargeCnt"]?.DeepClone(),
            ["arenaInfo"] = arena, ["ugi"] = CurrencyChanges.Project(account), ["nslc"] = new JsonArray(),
        });
    }

    private async Task<JsonObject?> LeagueRankAsync(ITimelineDirectory directory, int league, int page, bool previousWeek,
        long now, CancellationToken token)
    {
        var ranks = state.Rankings(await directory.RankedPlayersAsync(token), league, previousWeek);
        if (page == 0)
        {
            var preview = state.HasChallengerTable(league) && !previousWeek ? ranks.Take(content.ChallengerPreviewSize) : [];
            return RankReply(now, preview, challengerPage: true);
        }
        var offset = ((long)page - 1) * RankPageSize;
        return RankReply(now, offset < ranks.Length ? ranks.Skip((int)offset).Take(RankPageSize) : []);
    }

    private async Task<JsonObject?> OpponentAsync(ITimelineDirectory directory, long id, int league, bool full, long now,
        CancellationToken token)
    {
        if (offline.Find(id) is { } recorded)
            return Reply(now, new()
            {
                ["opponentInfo"] = recorded.Snapshot(full),
                ["opponentRank"] = new JsonObject { ["arenaPoint"] = recorded.ArenaPoint, ["rank"] = 0, ["userCnt"] = 0 },
                ["nslc"] = new JsonArray(),
            });
        if (await directory.OpponentAsync(id, token) is not { } opponent || TimelineRoster.Read(opponent.Account) is not { } roster)
            return null;
        var players = await directory.RankedPlayersAsync(token);
        var previousWeek = league != state.League(opponent.Account) &&
            (int?)TimelineState.PersistedRank(opponent.Account)?["prevLeagueID"] == league;
        var ranks = state.Rankings(players, previousWeek ? league : state.League(opponent.Account), previousWeek);
        var entry = ranks.FirstOrDefault(row => row.Player.Account.Id == id);
        return Reply(now, new()
        {
            ["opponentInfo"] = TimelineRosterResponses.Opponent(opponent, roster, state, content, full),
            ["opponentRank"] = new JsonObject
            {
                ["arenaPoint"] = entry?.Points ?? state.Points(opponent.Account),
                ["rank"] = entry?.Place ?? 0,
                ["userCnt"] = entry?.Count ?? ranks.Length,
            },
            ["nslc"] = new JsonArray(),
        });
    }

    private JsonObject Matched(Account account, TimelineMatch match, long now)
    {
        var arena = state.ProjectArena(account, now);
        var result = MatchDetails(account, match);
        result["arenaLife"] = arena["arenaLife"]?.DeepClone();
        result["arenaMaxLife"] = arena["arenaMaxLife"]?.DeepClone();
        result["arenaPoint"] = arena["arenaPoint"]?.DeepClone();
        result["weeklyPlayCount"] = arena["weeklyPlayCount"]?.DeepClone();
        result["winPoint"] = TimelineBattleService.WinPoints;
        result["losePoint"] = TimelineBattleService.LossPoints;
        result["winStreakBonus"] = 0;
        result["nextPriceType"] = 3;
        result["nextPriceValue"] = 0;
        result["nextPriceQty"] = match.NextPrice;
        result["matchMax"] = 20;
        return Reply(now, result);
    }

    private static JsonObject Started(Account account, TimelineMatch match, long now)
    {
        var result = MatchDetails(account, match);
        result["gameKey"] = match.GameKey;
        result["currentUserDeckNo"] = match.Deck;
        result["startIdx"] = match.Start;
        return Reply(now, result);
    }

    private static JsonObject MatchDetails(Account account, TimelineMatch match) => new()
    {
        ["opponent"] = match.Opponent.DeepClone(), ["opponentUID"] = match.OpponentId,
        ["opponentArenaPoint"] = match.Opponent["arenaPoint"]?.DeepClone(),
        ["matchCnt"] = match.Replacements, ["matchTime"] = match.MatchedAt,
        ["prevMatchList"] = new JsonArray(), ["nslc"] = new JsonArray(),
        ["ugi"] = CurrencyChanges.Project(account),
    };

    private JsonObject Finished(Account account, TimelineSettlement battle, long now)
    {
        var arena = state.ProjectArena(account, now);
        var attached = new JsonArray();
        if (battle.Tokens > 0)
            attached.Add(new JsonObject { ["type"] = 100, ["value"] = TimelineBattleService.Medal, ["qty"] = battle.Tokens,
                ["id"] = 0, ["orderID"] = 0, ["hl"] = 0 });
        var items = new JsonArray();
        foreach (var old in battle.Items.OfType<JsonObject>())
        {
            var serial = (long)old["isn"]!;
            if (account.Items.SingleOrDefault(item => item.InstanceId == serial) is { } live)
                items.Add(InventoryChanges.ProjectItem(live));
            else
            {
                var removed = old.DeepClone().AsObject();
                removed["qty"] = 0;
                items.Add(removed);
            }
        }
        var desc = new JsonObject
        {
            ["gameKey"] = battle.GameKey, ["win"] = battle.Result,
            ["prevArenaPoint"] = battle.PreviousPoints, ["addArenaPoint"] = battle.AddedPoints,
            ["currentArenaPoint"] = arena["arenaPoint"]?.DeepClone(), ["topPoint"] = arena["maxArenaPoint"]?.DeepClone(),
            ["arenaLife"] = arena["arenaLife"]?.DeepClone(), ["weeklyPlayCount"] = arena["weeklyPlayCount"]?.DeepClone(),
            ["winStreak"] = arena["winStreak"]?.DeepClone(), ["allKillBonusPoint"] = battle.AllKillBonus,
            ["winStreakBonusPoint"] = 0, ["dailyRewardCnt"] = arena["dailyRewardCnt"]?.DeepClone(),
            ["maxDailyRewardCnt"] = TimelineBattleService.DailyRewardLimit,
            ["attachedItemList"] = attached, ["updateItemList"] = items, ["isSendMail"] = 0,
            ["ugi"] = CurrencyChanges.Project(account), ["nslc"] = new JsonArray(),
        };
        if (battle.FuturePassPoints > 0) desc["addFuturePassPoint"] = battle.FuturePassPoints;
        return Reply(now, desc);
    }

    private static string? ReceiptKey(IReadOnlyDictionary<string, string> fields) =>
        fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;

    private async Task<JsonObject?> SocialRankAsync(long accountId, ITimelineDirectory directory, bool friends, long now,
        CancellationToken token)
    {
        var ids = friends ? await directory.FriendIdsAsync(token) : await directory.AllianceIdsAsync(token);
        if (ids.Length == 0) return RankReply(now, [], social: true);
        var members = ids.ToHashSet();
        members.Add(accountId);
        var players = await directory.RankedPlayersAsync(token);
        return RankReply(now, state.Rankings(players.Where(row => members.Contains(row.Account.Id)), null, previousWeek: false),
            social: true);
    }

    private static JsonObject History(Account account)
    {
        var saved = TimelineState.Saved(account);
        return new()
        {
            ["err"] = 0,
            ["normalHistory"] = saved?["normalHistory"]?.DeepClone() ?? new JsonArray(),
            ["revengeHistory"] = saved?["revengeHistory"]?.DeepClone() ?? new JsonArray(),
            ["nslc"] = new JsonArray(),
        };
    }

    private static JsonObject RankReply(long now, IEnumerable<TimelineRank> ranks, bool social = false, bool challengerPage = false) =>
        Reply(now, new()
        {
            ["ranklist"] = new JsonArray(ranks.Select(entry => (JsonNode)TimelineRosterResponses.Rank(entry, social, challengerPage)).ToArray()),
            ["nslc"] = new JsonArray(),
        });
}
