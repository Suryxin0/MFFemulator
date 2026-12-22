using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.WorldBoss;
using MFFemulator.Infrastructure.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol.WorldBoss;

internal sealed class WorldBossRequests(WorldBossService bosses, WorldBossContent content,
    AccountAdministration accounts, WorldBossRankStore rankings, TimeProvider clock, StartupResponses startup)
{
    public async Task<JsonObject?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> fields, CancellationToken token)
    {
        var identity = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        switch (operation)
        {
            case "GetBossRaidInfo":
            case "EnterBossRaid":
            case "GetBossRaidPracticeResult":
                if (await accounts.LoadGameAccountAsync(session, token) is not { } account) return null;
                var now = clock.GetUtcNow().ToUnixTimeSeconds();
                if (operation == "GetBossRaidInfo") return Reply(now, Lobby(account, bosses.Lobby(account, now)));
                if (!Number(fields, "rID", out var raidId) || bosses.FindStage(raidId) is not { } stage) return null;
                if (operation == "GetBossRaidPracticeResult")
                {
                    var practice = Wallet(account);
                    WriteScore(practice, bosses.PracticeScore(account, stage,
                        Number(fields, "remainTime", out var practiceTime) ? practiceTime : null,
                        fields.TryGetValue("heroes", out var trainingTeam) ? DecodeIds(trainingTeam) : null));
                    return Reply(now, practice);
                }
                var lobby = Lobby(account, bosses.Lobby(account, now));
                lobby["rID"] = raidId;
                lobby["raidID"] = raidId;
                lobby["raidGID"] = stage.Group;
                lobby["deckList"] = Deck(stage.Group, bosses.Deck(account, stage.Group));
                return Reply(now, lobby);
            case "ChangeBossRaidDeck":
                if (!Number(fields, "raidGID", out var group) || ParseDeck(fields, bosses.DeckLength) is not { } deck) return null;
                return await bosses.SaveDeckAsync(session, group, deck, identity, (_, rows, now) => Reply(now,
                    new JsonObject { ["raidGID"] = group, ["deckList"] = Deck(group, rows) }), token);
            case "StartWorldBossRaid":
                if (Number(fields, "ei", out var eventId) && eventId > 0 || !Number(fields, "rID", out var startRaid) ||
                    fields.GetValueOrDefault("heroes") is not { } heroes ||
                    DecodeIds(heroes) is not { } team || DecodeIds(fields.GetValueOrDefault("helper", "")) is not { } helpers)
                    return null;
                return await bosses.StartAsync(session, new(startRaid, team, helpers, identity,
                    IsSet(fields.GetValueOrDefault("challengeMode"))), (account, result, now) =>
                {
                    var desc = Wallet(account);
                    desc["raidID"] = result.Stage.RaidId;
                    desc["raidTypeCode"] = 1;
                    desc["gameKey"] = result.GameKey;
                    desc["heroes"] = heroes;
                    desc["helper"] = fields.GetValueOrDefault("helper", "");
                    desc["activeAbilityList"] = "";
                    WriteContinue(desc, result.ContinueRemaining);
                    desc["isEnableContinue"] = result.ContinueRemaining > 0 ? 1 : 0;
                    return Reply(now, desc);
                }, token);
            case "ContinueBossRaid":
                if (!Number(fields, "raidID", out var continueRaid)) return null;
                return await bosses.ContinueAsync(session, continueRaid, identity, (profile, remaining, now) =>
                {
                    var desc = Wallet(profile);
                    desc["remainCash"] = profile.Balances.Where(balance => balance.Resource is "gcashFree" or "gcashPay")
                        .Sum(balance => balance.Amount);
                    WriteContinue(desc, remaining);
                    return Reply(now, desc);
                }, token);
            case "FinishWorldBossRaid":
                if (fields.GetValueOrDefault("gameKey") is not { } gameKey || !Number(fields, "finishType", out var finish))
                    return null;
                return await bosses.FinishAsync(session, gameKey, finish == 1,
                    Number(fields, "clearTime", out var time) ? time : null,
                    Number(fields, "totalRemainHP", out var health) ? health : null,
                    Number(fields, "remainTime", out var remaining) ? remaining : null, Finish, token);
            case "CompleteBossRaidAchievement":
                if (!Number(fields, "raidID", out var lockedRaid) || !Number(fields, "type", out var paid)) return null;
                return await bosses.CompleteMissionsAsync(session, lockedRaid, paid == 1, identity, Unlock, token);
            case "ChangeDailyBossRaid":
                if (!Number(fields, "dailyType", out var dailyType) ||
                    DecodeIds(fields.GetValueOrDefault("tg", "")) is not { } targets) return null;
                return await bosses.RerollAsync(session, dailyType, targets, identity, (profile, change, now) =>
                {
                    var desc = Wallet(profile);
                    desc["dstRID"] = change.Group;
                    desc["dailyType"] = change.Type;
                    desc["drcnt"] = change.CostCount;
                    desc["history"] = Numbers(change.History);
                    return Reply(now, desc);
                }, token);
            case "GetWorldBossBonusReward":
                return await bosses.ClaimBonusAsync(session, identity, (profile, bonus, now) => Reply(now,
                    new JsonObject { ["bonusCount"] = bonus.Count, ["unreadMailCount"] = MailboxService.Count(profile, now),
                        ["isSendMail"] = bonus.Reward is null ? 0 : 2,
                        ["attachedItemList"] = RewardRows(bonus.Reward is { } reward ? [reward] : []),
                        ["updateItemList"] = new JsonArray() }), token);
            case "ViewWorldBossRaidRank":
                if (!Number(fields, "rGID", out var rankedGroup) || !Number(fields, "pg", out var page) ||
                    await rankings.ReadAsync(session, rankedGroup, token) is not { } standings) return null;
                return Rank(session.AccountId, standings, page, clock.GetUtcNow().ToUnixTimeSeconds());
            case "UsedHeroRank":
                if (!Number(fields, "rankType", out var rankType) || rankType is not (3 or 4) ||
                    !Number(fields, "value1", out var difficulty) || !Number(fields, "value2", out var popularGroup) ||
                    await accounts.LoadGameAccountAsync(session, token) is not { } viewer ||
                    await rankings.ReadPopularityAsync(session, popularGroup, difficulty, rankType == 4, token) is not { } popularity)
                    return null;
                return Popularity(viewer, rankType, difficulty, popularGroup, popularity, clock.GetUtcNow().ToUnixTimeSeconds());
            default:
                return null;
        }
    }

    private static JsonObject Wallet(Account account) => new() { ["ugi"] = CurrencyChanges.Project(account) };

    private JsonObject Popularity(Account account, int type, int difficulty, int group, RaidPopularityRow[] rows, long now) =>
        Reply(now, new()
        {
            ["ranks"] = new JsonArray(rows.Select(row => (JsonNode)new JsonObject
            {
                ["id"] = row.HeroGroup, ["rank"] = row.Rank, ["rate"] = row.Rate,
                // The client uses this sentinel when it has no previous rank to compare.
                ["ud"] = -9_999_999,
            }).ToArray()),
            ["type"] = type, ["value1"] = difficulty, ["value2"] = group, ["updated"] = 1, ["version"] = now,
            ["deckList"] = Deck(group, bosses.Deck(account, group)),
            ["nslc"] = startup.Copy("SyncData", now)["desc"]!["nslc"]!.DeepClone(),
        });

    private static JsonObject Lobby(Account account, RaidLobby state)
    {
        var desc = Wallet(account);
        desc["playRaidCnt"] = state.DailyCount;
        desc["maxPlayRaidCnt"] = state.DailyLimit;
        desc["drcnt"] = state.RerollCount;
        desc["usedRaidHeroes"] = Numbers(state.Used);
        desc["legendUsedRaidHeroes"] = Numbers(state.LegendUsed);
        desc["bestClearWorldBossDiff"] = state.BestDifficulty;
        desc["raidInfo"] = new JsonObject
        {
            ["isEnableRaid"] = 1,
            ["rankInfo"] = new JsonArray(state.Masters.Select(rank => (JsonNode)new JsonObject
            {
                ["raidGroupID"] = rank.Group,
                ["bsc"] = rank.Score ?? 0,
                ["mstLv"] = rank.Level,
                ["mstExp"] = rank.Points,
            }).ToArray()),
            ["raidList"] = new JsonArray(state.Stages.Select(Stage).ToArray()),
            ["raidLevel"] = RaidLevel(state),
            ["bonusCount"] = state.BonusCount,
        };
        var info = desc["raidInfo"]!.AsObject();
        foreach (var today in state.Today)
        {
            var field = today.Type switch { 1 => "dailyUltimate", 2 => "dailyLegend", _ => "dailyMythic" };
            info[field] = today.Group;
            info[field + "List"] = Numbers(today.Candidates);
        }
        return desc;
    }

    private static JsonNode Stage(RaidStageState state)
    {
        var result = new JsonObject
        {
            ["isOpen"] = state.Open ? 1 : 0,
            ["rID"] = state.Stage.RaidId,
            ["isActive"] = state.Active ? 1 : 0,
            ["isClear"] = state.Cleared ? 1 : 0,
            ["fc"] = state.Cleared ? 1 : 0,
            ["lockReason"] = new JsonObject
            {
                ["lockAchieve"] = state.Achievement ? 1 : 0,
                ["lockStage"] = state.StageCondition ? 1 : 0,
                ["lockHero"] = 1,
            },
        };
        if (state.AbilityGroups is { } groups) result["al"] = Numbers(groups);
        return result;
    }

    private static JsonObject RaidLevel(RaidLobby state) => new() { ["rLevel"] = state.Level, ["exp"] = state.Points };

    private static JsonObject Finish(Account account, RaidFinish finish, long now)
    {
        var desc = Lobby(account, finish.Lobby);
        desc["raidLevel"] = RaidLevel(finish.Lobby);
        desc["unreadMailCount"] = MailboxService.Count(account, now);
        WriteScore(desc, finish.Score);
        if (finish.Missions.Count > 0) desc["achievement"] = MissionRows(finish.Missions);
        if (finish.Potential.Count > 0) desc["potentialList"] = new JsonArray(finish.Potential.Select(row =>
            (JsonNode)new JsonObject { ["gid"] = row.Group, ["psp"] = row.Points }).ToArray());
        if (finish.Won)
        {
            desc["rewardList"] = new JsonObject { ["fcReward"] = Reward(finish.First), ["cReward"] = Reward(finish.Normal),
                ["dReward"] = Reward(finish.Daily), ["mlReward"] = Reward(finish.Master), ["activeAbilityList"] = new JsonArray() };
        }
        StageCollectionRequests.WriteDrop(desc, finish.Collection);
        if (finish.FuturePassPoints > 0) desc["addFuturePassPoint"] = finish.FuturePassPoints;
        return Reply(now, desc);
    }

    private static void WriteContinue(JsonObject description, int remaining)
    {
        description["maxContinueCnt"] = remaining;
        description["nextContinuePrice"] = remaining > 0 ? WorldBossService.ContinuePrice : 0;
        description["vipRaidDiscountRate"] = 0;
    }

    private static void WriteScore(JsonObject description, RaidScore score)
    {
        if (score.Growth is { } growth) description["gSco"] = growth;
        if (score.Conquest is { } conquest) description["cSco"] = conquest;
    }

    private static JsonObject Reward(RaidRewardResult result) => result.Rewards.Count == 0 ? new() : new()
    {
        ["isSendMail"] = result.MailFlag,
        ["attachedItemList"] = RewardRows(result.Rewards),
        ["updateItemList"] = new JsonArray(result.Items.DistinctBy(item => item.InstanceId)
            .Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray()),
    };

    private JsonObject Rank(long account, IReadOnlyList<WorldBossStanding> standings, int page, long now)
    {
        var rows = standings.Select((row, index) => (Row: row, Place: index + 1)).ToArray();
        var own = rows.FirstOrDefault(row => row.Row.AccountId == account);
        var skip = (long)page * content.Rank.PageSize;
        return Reply(now, new()
        {
            ["raidRank"] = new JsonArray(rows.Take(content.Rank.Maximum).Skip((int)Math.Min(skip, content.Rank.Maximum))
                .Take(content.Rank.PageSize)
                .Select(row => (JsonNode)new JsonObject
                {
                    ["rank"] = row.Place, ["sco"] = row.Row.Score, ["uID"] = row.Row.AccountId,
                    ["nick"] = string.IsNullOrEmpty(row.Row.Nickname) ? AccountResponses.Nickname(row.Row.AccountId) : row.Row.Nickname,
                    ["hl"] = row.Row.Heroes,
                }).ToArray()),
            ["myRank"] = new JsonObject { ["rank"] = own.Place, ["score"] = own.Row?.Score ?? 0, ["hIDs"] = own.Row?.Heroes ?? "" },
        });
    }

    private static JsonObject Unlock(Account account, RaidUnlockResult unlock, long now)
    {
        var desc = Lobby(account, unlock.Lobby);
        desc["type"] = unlock.Paid ? 1 : 0;
        desc["achievement"] = MissionRows(unlock.Missions);
        desc["unreadMailCount"] = MailboxService.Count(account, now);
        desc["rList"] = new JsonArray(unlock.Rewards.Select(reward => (JsonNode)new JsonObject
        {
            ["isSendMail"] = reward.Mailed ? 2 : 0,
            ["attachedItemList"] = RewardRows(reward.Rewards),
            ["updateItemList"] = new JsonArray(reward.Items.DistinctBy(item => item.InstanceId)
                .Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray()),
        }).ToArray());
        return Reply(now, desc);
    }

    internal static void WriteMissions(JsonObject description, IReadOnlyList<RaidMissionState> missions)
    {
        if (missions.Count == 0) return;
        var payload = description["achievementList"] as JsonObject;
        if (payload is null) description["achievementList"] = payload = new JsonObject();
        var complete = payload["completeList"] as JsonArray;
        if (complete is null) payload["completeList"] = complete = new JsonArray();
        var progress = payload["progressList"] as JsonArray;
        if (progress is null) payload["progressList"] = progress = new JsonArray();
        foreach (var mission in missions)
        {
            var prior = progress.OfType<JsonObject>().FirstOrDefault(row => (int?)row["achID"] == mission.Id);
            if (mission.Status == 2)
            {
                if (prior is not null) progress.Remove(prior);
                if (!complete.Any(entry => (int?)entry == mission.Id)) complete.Add(mission.Id);
            }
            else if (!complete.Any(entry => (int?)entry == mission.Id))
            {
                if (prior is null) progress.Add(Mission(mission));
                else
                {
                    prior["acc"] = Math.Max((int?)prior["acc"] ?? 0, mission.Count);
                    prior["state"] = Math.Max((int?)prior["state"] ?? 0, mission.Status);
                }
            }
        }
    }

    private static JsonArray MissionRows(IReadOnlyList<RaidMissionState> rows) =>
        new(rows.Select(row => (JsonNode)Mission(row)).ToArray());

    private static JsonObject Mission(RaidMissionState row) =>
        new() { ["achID"] = row.Id, ["acc"] = row.Count, ["state"] = row.Status };

    private static JsonObject Deck(int group, IReadOnlyList<RaidDeck> deck) => new()
    {
        ["raidGID"] = group,
        ["deckInfo"] = new JsonArray(deck.Select(row => (JsonNode)new JsonObject
        {
            ["deckNo"] = row.Number,
            ["hSlots"] = Numbers(row.Heroes),
            ["hhSlots"] = Numbers(row.Helpers),
            ["dealerIndex"] = row.Dealer,
            ["teamBuffPreset"] = row.Buff,
        }).ToArray()),
    };

    private static RaidDeck[]? ParseDeck(IReadOnlyDictionary<string, string> fields, int count)
    {
        if (CsvIds(fields.GetValueOrDefault("dealerIndex", "")) is not { } dealers ||
            CsvIds(fields.GetValueOrDefault("teamBuffPreset", "")) is not { } buffs) return null;
        var deck = new RaidDeck[count];
        for (var number = 1; number <= deck.Length; number++)
        {
            if (CsvIds(fields.GetValueOrDefault($"heroGID{number}", "")) is not { } heroes ||
                CsvIds(fields.GetValueOrDefault($"hheroGID{number}", "")) is not { } helpers) return null;
            deck[number - 1] = new(number, heroes, helpers, dealers.ElementAtOrDefault(number - 1), buffs.ElementAtOrDefault(number - 1));
        }
        return deck;
    }

    private static JsonArray Numbers(IEnumerable<int> values) => new(values.Select(value => (JsonNode)JsonValue.Create(value)!).ToArray());

    private static int[]? DecodeIds(string encoded)
    {
        try { return CsvIds(Encoding.ASCII.GetString(Convert.FromBase64String(encoded.Replace(' ', '+')))); }
        catch (FormatException) { return null; }
    }

    private static int[]? CsvIds(string fields)
    {
        if (fields.Length == 0) return [];
        var values = fields.Split(',');
        var result = new int[values.Length];
        for (var i = 0; i < values.Length; i++)
            if (values[i].Length > 0 && !int.TryParse(values[i], NumberStyles.None, CultureInfo.InvariantCulture, out result[i]))
                return null;
        return result;
    }
}
