using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Inventory;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol.Alliance;

internal sealed class AllianceRequests(AllianceService alliances, AllianceBattleService battles, AllianceDominationService domination,
    AllianceSupportService support)
{
    internal static bool Handles(string operation) => operation is
        "GetMyAllianceInfo" or "ViewAllianceInfo" or "GetAllianceReqJoinList" or "GetSuggestionAllianceList" or
        "SearchAlliance" or "CreateAlliance" or "JoinAlliance" or "CancelAllianceJoin" or "DecideAllianceReqJoin" or
        "WithdrawAlliance" or "DisbandAlliance" or "ChangeAllianceSetting" or "ChangeAllianceName" or
        "ChangeAllianceEmblem" or "ChangeAllianceMemberClass" or "AttendAlliance" or "ContributeAllianceShop" or
        "EnterAlliancePveLobby" or "GetAlliancePveRankByPage" or "StartAlliancePve" or "StartAlliancePveTrain" or "FinishAlliancePve" or
        "GetAllianceDominationInfo" or "GetAllianceDominationTopRankPerPage" or "MatchAllianceDomination" or
        "ChangeAllianceDominationTimeGroup" or "CancelMatchAllianceDomination" or
        "GetAllianceDominationDefenseList" or "ChangeAllianceDominationDefense" or "StartAllianceDomination" or
        "FinishAllianceDomination" or "GetAllianceDominationPhaseReward" or "GetAllianceDominationFinishReward" or
        "GetAllianceDominationRewardCheck" or "UpdateDeckAllianceDomination" or
        "GetMyAllianceRequestSupportInfo" or "SetAllianceRequestSupport" or "GiveAllianceRequestSupport" or
        "CancelAllianceRequestSupport" or "GetAllianceRequestSupport";

    internal Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        var id = Long(fields, "guID");
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        return operation switch
        {
            "GetMyAllianceInfo" => ReadMyAllianceAsync(session, token),
            "ViewAllianceInfo" when id is long target =>
                alliances.ReadAsync(session, target, (account, view, now) => Reply(now, Info(account, view, now)), token),
            "GetAllianceReqJoinList" when id is long target => alliances.ReadAsync<JsonObject>(session, target,
                (account, view, now) => Reply(now, new JsonObject { ["reqUserList"] = view.Membership is
                    { Role: AllianceRole.Leader or AllianceRole.Officer } member && member.AllianceId == target
                    ? new JsonArray(view.Applicants.Select(row => Member(row, view.Alliance!)).ToArray()) : new JsonArray() }), token),
            "GetSuggestionAllianceList" => alliances.SearchAsync(session, null, Country(fields),
                (rows, now) => Reply(now, new JsonObject
                {
                    ["sgs"] = 0,
                    ["sgl"] = new JsonArray(rows.Select(row => Guild(row)).ToArray())
                }), token),
            "SearchAlliance" when DecodedText(fields, "guildName") is { } name =>
                alliances.SearchAsync(session, name, null,
                    (rows, now) => Reply(now, rows.FirstOrDefault() is { } match
                        ? new JsonObject { ["pgld"] = Guild(match), ["cMemCnt"] = match.Members.Length } : new JsonObject()), token),
            "EnterAlliancePveLobby" => battles.LobbyAsync(session, Lobby, token),
            "GetAlliancePveRankByPage" when Number(fields, "page", out var rankPage) =>
                battles.WeeklyAsync(session, (_, _, weekly, now) => Reply(now, new JsonObject
                    { ["gwRank"] = WeeklyRankPage(weekly.Current, rankPage), ["gwJoinCnt"] = weekly.Current.Length }), token),
            "StartAlliancePve" or "StartAlliancePveTrain" when ParseStart(operation, fields) is { } start =>
                battles.StartAsync(session, start, fingerprint, Started, token),
            "FinishAlliancePve" when ParseFinish(fields) is { } request =>
                battles.FinishAsync(session, request, Finished, token),
            "GetAllianceDominationInfo" => domination.ReadAsync(session, DominationLobby, token),
            "GetAllianceDominationRewardCheck" => domination.ReadAsync(session, DominationRewardCheck, token),
            "UpdateDeckAllianceDomination" when ParseDominationPresets(fields) is { } decks =>
                domination.SaveDecksAsync(session, decks, fingerprint, (rows, now) =>
                    Reply(now, new() { ["deckList"] = rows }), token),
            "GetAllianceDominationTopRankPerPage" when Number(fields, "page", out var page) =>
                domination.RanksAsync(session, (rows, now) => DominationRankPage(rows, page, now), token),
            "GetAllianceDominationDefenseList" when Number(fields, "area", out var requestedArea) =>
                domination.ReadAsync(session, (lobby, now) => DominationDefense(lobby, requestedArea, now), token),
            "ChangeAllianceDominationDefense" when Number(fields, "area", out var guardArea) &&
                Number(fields, "orderNo", out var guardOrder) && DominationDeck(fields, "heroListFirst") is { } guardFirst &&
                DominationDeck(fields, "heroListSecond") is { } guardSecond =>
                domination.DefendAsync(session, guardArea, guardOrder, guardFirst, guardSecond, fingerprint,
                    (lobby, now) => DominationDefense(lobby, guardArea, now), token),
            "StartAllianceDomination" when ParseDominationAttack(fields) is { } attack =>
                domination.StartAttackAsync(session, attack, fingerprint, DominationStarted, token),
            "FinishAllianceDomination" when fields.GetValueOrDefault("gameKey") is { } gameKey && Number(fields, "finish", out var outcome) =>
                domination.FinishAttackAsync(session, gameKey, outcome, DecodedText(fields, "hp"), DominationFinished, token),
            "GetAllianceDominationPhaseReward" or "GetAllianceDominationFinishReward" =>
                domination.ClaimAsync(session, operation == "GetAllianceDominationFinishReward", fingerprint, DominationReward, token),
            "MatchAllianceDomination" when id is long group && Number(fields, "tg", out var time) =>
                domination.UpdateAsync(session, group, DominationRegistrationAction.Register, time, fingerprint, DominationLobby, token),
            "ChangeAllianceDominationTimeGroup" when id is long group && Number(fields, "tg", out var time) =>
                domination.UpdateAsync(session, group, DominationRegistrationAction.ChangeTime, time, fingerprint, DominationLobby, token),
            "CancelMatchAllianceDomination" when id is long group =>
                domination.UpdateAsync(session, group, DominationRegistrationAction.Cancel, null, fingerprint, DominationLobby, token),
            "GetMyAllianceRequestSupportInfo" =>
                support.ReadAsync(session, (view, now) => Reply(now, SupportInfo(view)), token),
            "SetAllianceRequestSupport" when Number(fields, "reqSrtID", out var requested) =>
                support.ExecuteAsync(session, new RequestAllianceSupport(requested), fingerprint, SupportChanged, token),
            "GiveAllianceRequestSupport" when Long(fields, "target") is long recipient &&
                Number(fields, "reqSrtID", out var material) && Number(fields, "supportCnt", out var units) =>
                support.ExecuteAsync(session, new GiveAllianceSupport(recipient, material, units), fingerprint, SupportChanged, token),
            "CancelAllianceRequestSupport" or "GetAllianceRequestSupport" =>
                support.ExecuteAsync(session, new CloseAllianceSupport(operation == "CancelAllianceRequestSupport"),
                    fingerprint, SupportChanged, token),
            _ when ParseAction(operation, id, fields) is { } action =>
                alliances.ApplyAsync(session, action, fingerprint, Changed, token),
            _ => Task.FromResult<JsonObject?>(null)
        };
    }

    private async Task<JsonObject?> ReadMyAllianceAsync(AccountSession session, CancellationToken token)
    {
        if (await battles.WeeklyAsync(session, (account, view, weekly, now) =>
        {
            var desc = MyInfo(account, view, now);
            WriteWeeklyAlliance(desc, view, weekly);
            desc["unreadMailCount"] = MailboxService.Count(account, now);
            return Reply(now, desc);
        }, token) is not { } response)
            return null;
        return await support.ReadAsync(session, (view, _) =>
        {
            foreach (var (key, field) in SupportInfo(view)) response["desc"]![key] = field?.DeepClone();
            return response;
        }, token);
    }

    internal Task<JsonObject?> MailAfterWeeklyResetAsync(AccountSession session, Func<Account, long, JsonObject> respond,
        CancellationToken token) => battles.MailAfterWeeklyResetAsync(session, respond, token);

    public Task<JsonObject?> WriteLoginAsync(AccountSession session, JsonObject desc, CancellationToken token) =>
        battles.WeeklyAsync(session, (account, view, weekly, now) =>
        {
            var info = MyInfo(account, view, now);
            WriteWeeklyAlliance(info, view, weekly);
            if (desc["accountInfo"] is JsonObject profile)
            {
                profile["guID"] = MemberId(view);
                profile["gLv"] = MemberId(view) == 0 ? 0 : view.Level;
            }
            foreach (var field in new[] { "guID", "lastReqJoinGuID", "pgld", "mems", "cMemCnt" })
            {
                if (field is "pgld" or "mems" or "cMemCnt" && MemberId(view) == 0)
                    desc.Remove(field);
                else
                    desc[field] = info[field]?.DeepClone();
            }
            desc["unreadMailCount"] = MailboxService.Count(account, now);
            return desc;
        }, token);

    private static AllianceAction? ParseAction(string operation, long? id, IReadOnlyDictionary<string, string> fields)
    {
        if (operation == "CreateAlliance")
            return DecodedText(fields, "guildName") is { } name && fields.GetValueOrDefault("country") is { } country
                ? new CreateAlliance(name, country) : null;
        if (id is not long guild) return null;
        return operation switch
        {
            "JoinAlliance" => new ApplyToAlliance(guild),
            "CancelAllianceJoin" => new CancelAllianceApplication(guild),
            "DecideAllianceReqJoin" when Long(fields, "targetID") is long target && Boolean(fields, "decide") is bool accept =>
                new DecideAllianceApplication(guild, target, accept),
            "WithdrawAlliance" => new WithdrawAlliance(guild),
            "DisbandAlliance" => new DisbandAlliance(guild),
            "ChangeAllianceSetting" when DecodedText(fields, "notice") is { } notice &&
                fields.GetValueOrDefault("country") is { } country && Boolean(fields, "autoJoinYN") is bool autoJoin &&
                Number(fields, "lvt", out var level) && Number(fields, "grade", out var grade) =>
                new EditAlliance(guild, notice, country, autoJoin, level, grade),
            "ChangeAllianceName" when DecodedText(fields, "guName") is { } renamed => new RenameAlliance(guild, renamed),
            "ChangeAllianceEmblem" when fields.GetValueOrDefault("em") is { } emblem => new SetAllianceEmblem(guild, emblem),
            "ChangeAllianceMemberClass" when Long(fields, "targetID") is long member && Role(fields) is { } role =>
                new SetAllianceMemberRole(guild, member, role),
            "AttendAlliance" => new AttendAlliance(guild),
            "ContributeAllianceShop" when Number(fields, "cQty", out var coin) && Long(fields, "isn") is long serial &&
                Number(fields, "qty", out var quantity) && Number(fields, "iID", out var item) && Number(fields, "ty", out var type) =>
                new DonateToAlliance(guild, coin, serial, quantity, item, type),
            _ => null,
        };
    }

    private static AllianceBattleStart? ParseStart(string operation, IReadOnlyDictionary<string, string> fields)
    {
        if (Long(fields, "aId") is not long id || BattleMode(fields) is not { } mode ||
            DecodedText(fields, "heroGroupIDList") is not { } list) return null;
        var heroes = new List<int>();
        foreach (var field in list.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var hero)) return null;
            heroes.Add(hero);
        }
        if (operation == "StartAlliancePveTrain")
            return Number(fields, "chapter", out var chapter) ? new(id, mode, heroes.ToArray(), chapter) : null;
        return new(id, mode, heroes.ToArray(), null);
    }

    private static AllianceBattleFinish? ParseFinish(IReadOnlyDictionary<string, string> fields)
    {
        if (Long(fields, "aId") is not long id || Long(fields, "cs") is not long score ||
            BattleMode(fields) is not { } mode || !Number(fields, "stageID", out var stage) ||
            fields.GetValueOrDefault("gameKey") is not { } key) return null;
        return new(id, key, stage, mode, score, Number(fields, "clearStep", out var step) ? step : null,
            Number(fields, "teamBuffPreset", out var preset) ? preset : null);
    }

    private static AllianceBattleMode? BattleMode(IReadOnlyDictionary<string, string> fields) =>
        Number(fields, "ty", out var mode) && Enum.IsDefined((AllianceBattleMode)mode) ? (AllianceBattleMode)mode : null;

    private static AllianceRole? Role(IReadOnlyDictionary<string, string> fields) =>
        int.TryParse(fields.GetValueOrDefault("grade"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var role) &&
        Enum.IsDefined((AllianceRole)role) ? (AllianceRole)role : null;

    private static int[]? DominationDeck(IReadOnlyDictionary<string, string> fields, string key)
    {
        var encoded = fields.GetValueOrDefault(key);
        if (encoded is null) return null;
        if (encoded.Length == 0) return [];
        var decoded = DecodedText(fields, key);
        if (decoded is null) return null;
        var slots = decoded.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var parsed = new int[slots.Length];
        for (var slot = 0; slot < slots.Length; slot++)
            if (!int.TryParse(slots[slot], NumberStyles.None, CultureInfo.InvariantCulture, out parsed[slot]))
                return null;
        return parsed;
    }

    private static DominationBattleStart? ParseDominationAttack(IReadOnlyDictionary<string, string> fields) =>
        Number(fields, "area", out var area) && Number(fields, "targetOrderNo", out var order) &&
        Long(fields, "targetGUID") is long guild && Long(fields, "targetUID") is long uid &&
        DominationDeck(fields, "heroListFirst") is { } first && DominationDeck(fields, "heroListSecond") is { } second
            ? new(area, order, guild, uid, first, second) : null;

    private static DominationDeckUpdate[]? ParseDominationPresets(IReadOnlyDictionary<string, string> fields)
    {
        const int sideSize = 3;
        if (DecodedText(fields, "updateDeck") is not { } text) return null;
        var entries = text.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var decks = new DominationDeckUpdate[entries.Length];
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i].Split(':', 2);
            if (entry.Length != 2 || !int.TryParse(entry[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                return null;
            var slots = entry[1].Split('-');
            var groups = new int[sideSize * 2];
            if (slots.Length != groups.Length) return null;
            for (var j = 0; j < slots.Length; j++)
                if (!int.TryParse(slots[j], NumberStyles.None, CultureInfo.InvariantCulture, out groups[j])) return null;
            decks[i] = new(number, groups[..sideSize], groups[sideSize..]);
        }
        return decks;
    }

    private static JsonObject Changed(Account account, AllianceChange change, long now)
    {
        var desc = Info(account, change.View, now);
        desc["state"] = MemberId(change.View) == 0 ? 0 : 1;
        desc["allianceState"] = desc["state"]!.DeepClone();
        desc["addAlliPoint"] = change.AddedPoints;
        desc["addExp"] = change.AddedExperience;
        desc["addShopExp"] = change.AddedShopExperience;
        desc["addCoin"] = change.Rewards.Where(reward => reward.Type == 3).Sum(reward => reward.Quantity);
        if (change.ChangedMember is long member) desc["targetID"] = member;
        var items = Items(change.AddedItems);
        if (change.ConsumedItem is { } used)
            items.Add(new JsonObject { ["isn"] = used.InstanceId, ["qty"] = used.Quantity, ["lockYN"] = used.LockYN });
        desc["updateItemList"] = items;
        desc["rewardList"] = RewardRows(change.Rewards);
        desc["unreadMailCount"] = MailboxService.Count(account, now);
        return Reply(now, desc);
    }

    private static JsonObject MyInfo(Account account, AllianceView view, long now)
    {
        var desc = Info(account, view, now);
        if (MemberId(view) == 0)
        {
            desc.Remove("pgld");
            desc.Remove("mems");
            desc["cMemCnt"] = 0;
        }
        return desc;
    }

    private static JsonObject Info(Account account, AllianceView view, long now)
    {
        var desc = new JsonObject
        {
            ["ugi"] = CurrencyChanges.Project(account), ["guID"] = MemberId(view),
            ["lastReqJoinGuID"] = view.Membership is { Role: AllianceRole.Applicant } request ? request.AllianceId : 0,
            ["tdayAttendCnt"] = AllianceService.TodayAttendance(view, now),
            ["ydayAttendCnt"] = AllianceService.YesterdayAttendance(view, now),
            ["nextMidnight"] = AllianceService.NextDay(now),
            ["alliAchievement"] = new JsonArray(),
            ["cMemCnt"] = view.Members.Length,
        };
        if (view.Alliance is { } alliance)
        {
            desc["pgld"] = Guild(view);
            desc["mems"] = new JsonArray(view.Members.Select(row => Member(row, alliance)).ToArray());
        }
        return desc;
    }

    private static JsonObject Guild(AllianceView view)
    {
        var alliance = view.Alliance!;
        var leader = view.Members.FirstOrDefault(row => row.Membership.Role == AllianceRole.Leader);
        return new JsonObject
        {
            ["guID"] = alliance.Id,
            ["gname"] = PlayerProfile.EncodeNickname(alliance.Name),
            ["countryCode"] = alliance.Country,
            ["notice"] = PlayerProfile.EncodeNickname(alliance.Notice),
            ["gEmblem"] = alliance.Emblem,
            ["glv"] = view.Level, ["gExp"] = alliance.LevelExperience,
            ["sLv"] = view.ShopLevel, ["sExp"] = alliance.ShopExperience, ["point"] = alliance.Point,
            ["owner"] = leader?.Membership.AccountId ?? 0,
            ["ownNick"] = leader is null ? "" : PlayerProfile.EncodedNickname(leader.Membership.AccountId, leader.Nickname),
            ["autoJoinYN"] = alliance.AutoJoin ? 1 : 0, ["lvt"] = alliance.JoinShieldLevel, ["lclvt"] = alliance.JoinGrade,
            ["cMemCnt"] = view.Members.Length, ["state"] = 0,
        };
    }

    private static JsonObject Member(AllianceMemberView row, AllianceRecord alliance)
    {
        var member = row.Membership;
        var profile = row.Profile is null ? null : JsonNode.Parse(row.Profile);
        return new JsonObject
        {
            ["uID"] = member.AccountId, ["guID"] = alliance.Id, ["mGrade"] = (int)member.Role,
            ["nick"] = PlayerProfile.EncodedNickname(member.AccountId, row.Nickname),
            ["alliance"] = PlayerProfile.EncodeNickname(alliance.Name),
            ["regTime"] = member.JoinedAt, ["lat"] = member.AttendedAt ?? 0, ["p"] = member.Contribution,
            ["sLv"] = (int?)profile?["sLv"] ?? 0, ["repHeroId"] = (long?)profile?["repHeroId"] ?? 0,
            ["repIconId"] = (int?)profile?["repIconId"] ?? 0, ["hID"] = (long?)profile?["repHeroId"] ?? 0,
        };
    }

    private static long MemberId(AllianceView view) => view.Membership is { Role: not AllianceRole.Applicant } member
        ? member.AllianceId : 0;

    private static JsonObject Lobby(Account account, AllianceBattleLobby lobby, long now)
    {
        var desc = Info(account, lobby.Alliance, now);
        WriteWeeklyAlliance(desc, lobby.Alliance, lobby.Weekly);
        desc["gwRank"] = WeeklyRankPage(lobby.Weekly.Current, 1);
        desc["gwJoinCnt"] = lobby.Weekly.Current.Length;
        desc["unreadMailCount"] = MailboxService.Count(account, now);
        var calendar = lobby.Calendar;
        var normal = lobby.Modes[AllianceBattleMode.Normal];
        var extreme = lobby.Modes[AllianceBattleMode.Extreme];
        var legend = lobby.Modes[AllianceBattleMode.Legend];
        var relay = lobby.Modes[AllianceBattleMode.Relay];
        var mode = calendar.Chapter % 7 == 3 ? AllianceBattleMode.Relay : AllianceBattleMode.Normal;
        desc["ty"] = (int)(lobby.Modes[mode].Count == 0 ? mode : AllianceBattleService.RetryMode(mode));
        desc["nScore"] = normal.Score; desc["hScore"] = extreme.Score; desc["lScore"] = legend.Score; desc["iScore"] = relay.Score;
        desc["pvePlayCnt"] = normal.Count;
        desc["curhardPlay"] = extreme.Count;
        desc["curLegendPlay"] = legend.Count;
        desc["curInfiniteModePlay"] = relay.Count;
        desc["maxHardPlay"] = 1; desc["maxLegendPlay"] = 1; desc["maxInfinitePlay"] = 1;
        desc["todayInfiniteChallengeHighestStep"] = relay.Step;
        desc["allianceBattleGroupID"] = calendar.Group;
        desc["nextResetTime"] = calendar.NextReset;
        desc["battleGroupInfo"] = new JsonObject
        {
            ["allianceBattleGroupID"] = calendar.Group, ["startAllianceBattleChapter"] = 1,
            ["startAllianceBattleGroupTime"] = calendar.GroupStart, ["nextAllianceBattleGroupTime"] = calendar.NextGroup,
            ["allianceBattleGroupTime"] = calendar.GroupDays, ["startAllianceBattleDiffTime"] = calendar.Chapter,
        };
        var used = new JsonObject();
        var presets = new JsonObject();
        foreach (var (type, state) in lobby.Modes.Where(entry => entry.Value.Count != 0))
        {
            var key = ((int)type).ToString(CultureInfo.InvariantCulture);
            used[key] = string.Join(',', state.Heroes);
            if (state.Preset is int preset) presets[key] = preset;
        }
        desc["usedHero"] = used;
        desc["usedTeamBuffPreset"] = presets;
        desc["abpRank"] = new JsonArray(lobby.Ranks.Select((rank, index) => (JsonNode)new JsonObject
        {
            ["nick"] = PlayerProfile.EncodeNickname(rank.Nickname), ["uID"] = rank.AccountId,
            ["allianceName"] = PlayerProfile.EncodeNickname(rank.AllianceName), ["allianceEmblem"] = rank.Emblem,
            ["rank"] = index + 1, ["score"] = rank.Score,
        }).ToArray());
        var mine = Array.FindIndex(lobby.Ranks.ToArray(), rank => rank.AccountId == account.Id);
        desc["abpMyRank"] = mine + 1;
        desc["abpMyscore"] = mine < 0 ? 0 : lobby.Ranks[mine].Score;
        desc["abpMyAllianceEmblem"] = lobby.Alliance.Alliance?.Emblem ?? "";
        desc["abpJoinCnt"] = lobby.Ranks.Count;
        return Reply(now, desc);
    }

    private static JsonObject Started(Account account, AllianceBattleStarted start, long now)
    {
        var desc = new JsonObject
        {
            ["ugi"] = CurrencyChanges.Project(account), ["stageID"] = start.Stage.Stage, ["chapter"] = start.Stage.Chapter,
            ["pveType"] = (int)start.Stage.Mode,
            ["bossMobId"] = start.Training ? 0 : start.Stage.Bosses.FirstOrDefault(),
            ["data"] = new JsonArray(start.Mobs.Select((mob, index) => (JsonNode)new JsonObject
                { ["mobID"] = mob.Id, ["idx"] = index, ["score"] = mob.Score }).ToArray())
        };
        if (start.GameKey is not null) desc["gameKey"] = int.Parse(start.GameKey, CultureInfo.InvariantCulture);
        if (start.Training) desc["heroGroupIDList"] = Numbers(start.Heroes);
        return Reply(now, desc);
    }

    private static JsonObject Finished(Account account, AllianceBattleFinished result, long now)
    {
        var desc = Info(account, result.Alliance, now);
        WriteWeeklyAlliance(desc, result.Alliance, result.Weekly);
        desc["ty"] = (int)AllianceBattleService.RetryMode(result.Mode);
        desc["preScore"] = result.PreviousScore;
        desc["calced"] = result.CalculatedScore;
        switch (result.Mode)
        {
            case AllianceBattleMode.Normal: desc["pvePlayCnt"] = result.State.Count; break;
            case AllianceBattleMode.Extreme: desc["curhardPlay"] = result.State.Count; break;
            case AllianceBattleMode.Legend: desc["curLegendPlay"] = result.State.Count; break;
            case AllianceBattleMode.Relay:
                desc["todayInfiniteChallengeHighestStep"] = result.State.Step;
                desc["curInfiniteModePlay"] = result.State.Count;
                break;
        }
        desc["rewardList"] = RewardRows(result.Rewards);
        desc["updateItemList"] = Items(result.Items);
        desc["unreadMailCount"] = MailboxService.Count(account, now);
        if (result.FuturePassPoints > 0) desc["addFuturePassPoint"] = result.FuturePassPoints;
        return Reply(now, desc);
    }

    private static JsonArray WeeklyRankPage(AllianceWeekStanding[] standings, int page)
    {
        const int pageSize = 20;
        var start = (Math.Max(1L, page) - 1) * pageSize;
        return start >= standings.Length ? new JsonArray() : new JsonArray(standings.Skip((int)start).Take(pageSize).Select(row =>
            (JsonNode)new JsonObject
            {
                ["guID"] = row.AllianceId,
                ["gname"] = PlayerProfile.EncodeNickname(row.Name),
                ["countryCode"] = row.Country,
                ["gEmblem"] = row.Emblem,
                ["gwPt"] = row.Score,
                ["gwRank"] = row.Rank,
                ["gwCurMvp"] = WeeklyMvp(row),
            }).ToArray());
    }

    private static void WriteWeeklyAlliance(JsonObject desc, AllianceView view, AllianceWeeklyRanks weekly)
    {
        if (view.Alliance is not { } alliance || desc["pgld"] is not JsonObject guild) return;
        var own = weekly.Current.FirstOrDefault(row => row.AllianceId == alliance.Id);
        var prior = weekly.Previous.FirstOrDefault(row => row.AllianceId == alliance.Id);
        guild["gwPt"] = own?.Score ?? 0;
        guild["gwRank"] = own?.Rank ?? 0;
        guild["gwCurMvp"] = WeeklyMvp(own);
        guild["gwBefMvp"] = WeeklyMvp(prior);
        foreach (var member in desc["mems"]!.AsArray().OfType<JsonObject>())
        {
            var score = own?.Members.FirstOrDefault(row => row.AccountId == (long?)member["uID"]);
            member["gwPt"] = score?.Score ?? 0;
            member["gwUt"] = score?.LastRoundAt ?? 0;
        }
    }

    private static string WeeklyMvp(AllianceWeekStanding? standing) =>
        standing is { Rank: 1 } ? PlayerProfile.EncodeNickname(standing.Members[0].Nickname) : "";

    private static JsonObject DominationLobby(AllianceDominationLobby lobby, long now)
    {
        var season = lobby.Season;
        var registered = lobby.Registration is { WithdrawnAt: null } row ? row.TimeGroup : 0;
        var schedule = new JsonObject();
        var groups = new JsonObject();
        var groupPhases = new JsonObject();
        // Group 0 uses the same timetable as group 1 in the observed payload.
        foreach (var (group, phases) in season.Schedule.OrderBy(entry => entry.Key)
                     .Prepend(new KeyValuePair<int, DominationPhase[]>(0, season.Schedule[1])))
        {
            var key = group.ToString(CultureInfo.InvariantCulture);
            schedule[key] = new JsonArray(phases.Select(phase => (JsonNode)new JsonObject
                { ["phase"] = phase.Number, ["startTime"] = phase.StartsAt, ["endTime"] = phase.EndsAt }).ToArray());
            var phase = phases.FirstOrDefault(entry => now < entry.EndsAt);
            groupPhases[key] = phase?.Number ?? phases.Length + 1;
            groups[key] = now < season.OpensAt + DominationSeason.RegistrationWindow ? 1 : 0;
        }
        var desc = new JsonObject
        {
            ["tg"] = registered,
            ["adMatchOrder"] = new JsonObject { ["tg"] = registered },
            ["isMatched"] = lobby.Game is null ? 0 : 1,
            ["leagueType"] = lobby.Game?.Map.League ?? 1,
            ["adRank"] = new JsonObject { ["total"] = 0, ["rankSeasonID"] = season.Id, ["rank"] = 0, ["rankPoint"] = 0 },
            ["adInfo"] = new JsonObject
            {
                ["openTime"] = season.OpensAt, ["seasonID"] = season.Id, ["openDay"] = 6,
                ["matchTime"] = DominationSeason.RegistrationWindow, ["waitTime"] = DominationSeason.MatchingWait,
                ["isActive"] = true, ["isActiveIntVal"] = 1,
                ["timeTable"] = schedule, ["groupPhaseList"] = groupPhases, ["groupStateList"] = groups,
            },
            ["adGameInfo"] = new JsonObject { ["phase"] = 0, ["groupNo"] = 0, ["areaList"] = new JsonArray(),
                ["allianceList"] = new JsonArray(), ["skillCoolTime"] = new JsonArray(), ["finalResult"] = new JsonArray() },
            ["adGameResult"] = new JsonArray(), ["adHistory"] = new JsonArray(),
            ["deckList"] = lobby.Decks ?? new JsonArray(),
            ["adConquredArea"] = 0, ["adWinCount"] = 0, ["adCurTotalPlayCount"] = 0,
        };
        if (lobby.Game is { } game)
            WriteDominationGame(desc, game, lobby, now);
        return Reply(now, desc);
    }

    private static void WriteDominationGame(JsonObject desc, DominationGameView game, AllianceDominationLobby lobby, long now)
    {
        var view = lobby.Alliance;
        var own = view.Alliance!.Id;
        var side = game.Ranks.Single(row => row.AllianceId == own);
        var played = game.State.Outcomes.Where(row => row.AccountId == view.Membership!.AccountId &&
            row.Generation == view.Membership.Generation).ToArray();
        var closed = game.State.ClosedPhases.Count;
        var final = closed == game.Schedule.Length;
        var phase = game.LivePhase?.Number ?? game.Schedule.FirstOrDefault(row => row.StartsAt > now)?.Number ?? game.Schedule.Length + 1;
        var group = game.Match.TimeGroup.ToString(CultureInfo.InvariantCulture);
        var timing = desc["adInfo"]!;
        timing["maxPhase"] = game.Schedule.Length + 1;
        timing["groupPhaseList"]![group] = phase;
        timing["groupStateList"]![group] = final ? 6 : game.LivePhase is not null ? 4 :
            now < game.Schedule[0].StartsAt ? 2 : 3;
        desc["adGameInfo"] = new JsonObject
        {
            ["phase"] = phase,
            ["step"] = phase,
            ["groupNo"] = game.State.Group,
            ["allianceList"] = new JsonArray(game.Sides.Select(alliance =>
            {
                var rank = game.Ranks.Single(row => row.AllianceId == alliance.Id);
                return (JsonNode)new JsonObject
                {
                    ["guID"] = alliance.Id, ["gname"] = PlayerProfile.EncodeNickname(alliance.Name),
                    ["countryCode"] = alliance.Country, ["gEmblem"] = alliance.Emblem,
                    ["totalAreaPoint"] = rank.Points, ["totalAreaAddPoint"] = 0,
                    ["memberList"] = new JsonArray(game.State.Members.Where(row => row.AllianceId == alliance.Id).Select(member =>
                        (JsonNode)new JsonObject { ["uID"] = member.AccountId, ["nick"] = PlayerProfile.EncodeNickname(member.Nickname) }).ToArray()),
                    ["phaseInfoList"] = new JsonArray(game.State.ClosedPhases.Select(recent => (JsonNode)new JsonObject
                    {
                        ["phase"] = recent.Number, ["phaseAddPoint"] = 0,
                    }).ToArray()),
                };
            }).ToArray()),
            ["areaList"] = new JsonArray(game.State.Areas.OrderBy(row => row.Key).Select(row => (JsonNode)new JsonObject
            {
                ["area"] = row.Key, ["owner"] = row.Value.AllianceId,
                ["areaDominationTime"] = row.Value.AllianceId == 0 ? 0 : row.Value.Since,
                ["state"] = game.Map.Areas[row.Key].StartingArea && row.Value.AllianceId != 0 ? 1 : 0,
                ["bc"] = game.State.Outcomes.Count(result => result.Area == row.Key && result.Result == 1),
            }).ToArray()),
            ["skillCoolTime"] = new JsonArray(),
            ["finalResult"] = final ? new JsonArray(game.Ranks.Select(rank => (JsonNode)new JsonObject
            {
                ["guID"] = rank.AllianceId, ["rank"] = rank.Rank, ["areap"] = rank.Points, ["winCount"] = rank.Wins,
                ["addale"] = game.Map.RankPrize(rank.Rank, rank.Points)?.Experience ?? 0,
                ["addasp"] = game.Map.RankPrize(rank.Rank, rank.Points)?.ShopExperience ?? 0,
            }).ToArray()) : new JsonArray(),
        };
        desc["adRank"] = new JsonObject
        {
            ["total"] = game.Sides.Length, ["rankSeasonID"] = game.Match.Season, ["rank"] = side.Rank, ["rankPoint"] = side.Points,
        };
        var rewards = game.RewardProgress(view.Membership!, now);
        desc["adCurTotalPlayCount"] = rewards.Attempts;
        desc["adConquredArea"] = rewards.Areas;
        desc["adWinCount"] = rewards.Wins;
        desc["adMyRecord"] = new JsonObject
        {
            ["dominationPlayCount"] = played.Length, ["lrph"] = lobby.LastPhaseReward, ["rrfl"] = lobby.FinalRewardClaimed ? 1 : 0,
            ["rwfl"] = lobby.ContributionRewardClaimed ? 1 : 0, ["defHeroList"] = new JsonArray(game.State.Guards.Where(row =>
                row.AccountId == view.Membership!.AccountId && row.Generation == view.Membership.Generation)
                .Select(guard => (JsonNode)new JsonObject
                {
                    ["area"] = guard.Area,
                    ["heroes"] = Numbers(JsonNode.Parse(guard.FirstHeroes)!.AsArray().Concat(JsonNode.Parse(guard.SecondHeroes)!.AsArray())
                        .Select(row => (int)row!["gid"]!)),
                }).ToArray()),
            ["dieHeroList"] = new JsonArray(),
            ["waitHeroList"] = new JsonArray(), ["dispatchHero"] = new JsonArray(),
        };
    }

    private static JsonObject DominationRewardCheck(AllianceDominationLobby lobby, long now)
    {
        var progress = lobby.Game is { } game && lobby.Alliance.Membership is { } member
            ? game.RewardProgress(member, now) : new DominationRewardProgress(0, 0, 0);
        return Reply(now, new()
        {
            ["adConquredArea"] = progress.Areas,
            ["adWinCount"] = progress.Wins,
            ["adCurTotalPlayCount"] = progress.Attempts,
        });
    }

    private static JsonObject DominationFinished(Account account, AllianceDominationLobby lobby, long now)
    {
        var result = DominationLobby(lobby, now);
        result["desc"]!["unreadMailCount"] = MailboxService.Count(account, now);
        return result;
    }

    private static JsonObject DominationDefense(AllianceDominationLobby lobby, int area, long now)
    {
        var result = DominationLobby(lobby, now);
        if (lobby.Game is not { } game || !game.State.Areas.TryGetValue(area, out var owner)) return result;
        if (owner.AllianceId == 0)
            result["desc"]!["adNPCAflag"] = new JsonArray();
        else
            result["desc"]!["adAreaDef"] = new JsonObject
            {
                ["area"] = area, ["guID"] = owner.AllianceId,
                ["defList"] = new JsonArray(game.State.Guards.Where(row => row.Area == area).OrderBy(row => row.Order)
                    .Select(guard => (JsonNode)new JsonObject
                    {
                        ["orderNo"] = guard.Order, ["uID"] = guard.AccountId,
                        ["heroListFirst"] = JsonNode.Parse(guard.FirstHeroes), ["heroListSecond"] = JsonNode.Parse(guard.SecondHeroes),
                        ["defenseCount"] = game.State.Outcomes.Count(row => row.Area == area && row.TargetAccountId == guard.AccountId),
                    }).ToArray()),
            };
        return result;
    }

    private static JsonObject DominationStarted(AllianceDominationLobby lobby,
        MFFemulator.Game.Alliance.DominationStarted start, long now)
    {
        var result = DominationLobby(lobby, now);
        var desc = result["desc"]!;
        var attack = start.Request;
        desc["gameKey"] = long.Parse(start.GameKey, CultureInfo.InvariantCulture);
        desc["area"] = attack.Area;
        desc["stageID"] = start.Stage;
        desc["targetguID"] = attack.TargetAlliance;
        desc["targetOrderNo"] = attack.Order;
        desc["targetGLv"] = start.OpponentLevel;
        desc["firstHeroList"] = Numbers(attack.First);
        desc["secondHeroList"] = Numbers(attack.Second);
        if (start.Opponent is { } opponent)
            desc["adOpponent"] = new JsonObject
            {
                ["uID"] = opponent.AccountId,
                ["heroListFirst"] = JsonNode.Parse(opponent.FirstHeroes),
                ["heroListSecond"] = JsonNode.Parse(opponent.SecondHeroes),
                ["cosList"] = new JsonArray(),
            };
        return result;
    }

    private static JsonObject DominationReward(Account account, AllianceDominationLobby lobby,
        MFFemulator.Game.Alliance.DominationReward award, long now)
    {
        var result = DominationLobby(lobby, now);
        var desc = result["desc"]!;
        var rows = award.Reward is { } reward ? RewardRows([reward]) : new JsonArray();
        if (award.Final)
        {
            var contribution = award.Contribution ?? [];
            desc["isGetRankReward"] = award.Granted;
            desc["isGetAttackReward"] = contribution.Length > 0;
            if (rows.Count != 0) desc["rankReward"] = rows[0]!.DeepClone();
            desc["attackReward"] = RewardRows(contribution);
            desc["unreadMailCount"] = MailboxService.Count(account, now);
        }
        else
        {
            desc["isGetReward"] = award.Granted;
            if (rows.Count != 0) desc["reward"] = rows[0]!.DeepClone();
        }
        desc["attachedItemList"] = rows;
        desc["updateItemList"] = Items(award.Items);
        desc["ugi"] = CurrencyChanges.Project(account);
        return result;
    }

    private static JsonObject DominationRankPage(DominationSideRank[] ranks, int page, long now)
    {
        const int pageSize = 10;
        var start = (Math.Max(1L, page) - 1) * pageSize;
        var selected = start >= ranks.Length ? [] : ranks.Skip((int)start).Take(pageSize).ToArray();
        return Reply(now, new JsonObject
        {
            ["page"] = page, ["adTopRankList"] = new JsonArray(selected.Select(rank => (JsonNode)new JsonObject
            {
                ["guID"] = rank.AllianceId, ["gname"] = PlayerProfile.EncodeNickname(rank.Name), ["gEmblem"] = rank.Emblem,
                ["rank"] = rank.Rank, ["rankPoint"] = rank.Points,
            }).ToArray()),
        });
    }

    private static JsonArray Items(IEnumerable<AccountItem> items) =>
        new(items.Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray());

    private static JsonObject SupportInfo(AllianceSupportView view) => new()
    {
        ["dARCnt"] = view.RequestCount,
        ["dASCnt"] = view.SupportCount,
        ["reqSrtmems"] = new JsonArray(view.Requests.Select(row => (JsonNode)new JsonObject
        {
            ["uID"] = row.AccountId, ["reqSrtID"] = row.Rule, ["reqSrtItemCnt"] = row.Quantity, ["repIconId"] = row.Icon,
        }).ToArray()),
    };

    private static JsonObject SupportChanged(AllianceSupportResult result, long now)
    {
        var desc = SupportInfo(result.View);
        if (result.RequestedRule is int id) desc["reqSrtID"] = id;
        desc["updateItemList"] = Items(result.Items);
        desc["rewardList"] = RewardRows(result.Rewards);
        desc["srtMems"] = new JsonArray(result.Supporters.Select(row => (JsonNode)new JsonObject
        {
            ["nick"] = PlayerProfile.EncodedNickname(row.AccountId, row.Nickname), ["repHeroId"] = row.Hero,
            ["repIconId"] = row.Icon, ["pg"] = row.Potential, ["supportItemCnt"] = row.Quantity,
        }).ToArray());
        return Reply(now, desc);
    }
    private static JsonArray Numbers(IEnumerable<int> ids) => new(ids.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray());
    private static long? Long(IReadOnlyDictionary<string, string> fields, string field) =>
        long.TryParse(fields.GetValueOrDefault(field), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    private static bool? Boolean(IReadOnlyDictionary<string, string> fields, string field) => fields.GetValueOrDefault(field)?.ToLowerInvariant() switch
    {
        "1" or "true" => true,
        "0" or "false" => false,
        _ => null,
    };
    private static string? Country(IReadOnlyDictionary<string, string> fields) =>
        fields.GetValueOrDefault("lang") is { } country and not "all" ? country : null;
    private static string? DecodedText(IReadOnlyDictionary<string, string> fields, string field)
    {
        if (fields.GetValueOrDefault(field) is not { } encoded) return null;
        try { return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return null; }
        catch (DecoderFallbackException) { return null; }
    }
}
