using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.ZombieSurvival;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class ZombieSurvivalRequests(ZombieSurvivalService survival)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        switch (operation)
        {
            case "ZombieSurvivalInfo":
                return survival.InfoAsync(session, fingerprint, Info, token);
            case "ZombieSurvivalRankList":
                return survival.ListAsync(session, (rows, now) => Reply(now, new() { ["rankInfoList"] = Ranks(rows) }), token);
            case "ZombieSurvivalRankUserInfo":
                if (!long.TryParse(fields.GetValueOrDefault("targetUID"), NumberStyles.None, CultureInfo.InvariantCulture, out var target))
                    break;
                return survival.RankDetailAsync(session, target, RankUser, token);
            case "StartZombieSurvival":
                if (!Number(fields, "step", out var step) || Heroes(fields.GetValueOrDefault("playHeros")) is not { } heroes) break;
                Number(fields, "autoRunCount", out var auto);
                long.TryParse(fields.GetValueOrDefault("autoRunClearTicketISN"), NumberStyles.None, CultureInfo.InvariantCulture,
                    out var serial);
                return survival.StartAsync(session, new(step, heroes, auto, serial), fingerprint,
                    (account, key, now) => Reply(now, new() { ["gameKey"] = key, ["ugi"] = CurrencyChanges.Project(account) }), token);
            case "FinishZombieSurvival":
                if (!Number(fields, "step", out var resultStep) || !fields.TryGetValue("gameKey", out var gameKey) ||
                    !Number(fields, "aliveHeroCount", out var alive) || !Number(fields, "normalKill", out var normal) ||
                    !Number(fields, "largeKill", out var large) || !Number(fields, "eliteKill", out var elite)) break;
                return survival.FinishAsync(session, new(gameKey, resultStep, alive, normal, large, elite), Finish, token);
            case "GetZombieSurvivalAchievementRewardAll":
                return survival.ClaimAsync(session, fingerprint, Claim, token);
        }
        return Task.FromResult<JsonObject?>(null);
    }

    public async Task IncludeObjectivesAsync(AccountSession session, JsonObject desc, CancellationToken token)
    {
        var objectives = await survival.ProgressAsync(session, token);
        var result = desc["achievement"] as JsonArray ?? [];
        foreach (var row in result.OfType<JsonObject>().Where(row => objectives.Any(objective =>
                     (int?)row["achID"] == objective.Id)).ToArray()) result.Remove(row);
        foreach (var row in Achievements(objectives)) result.Add(row!.DeepClone());
        if (desc["achievement"] != result) desc["achievement"] = result;
    }

    private static IReadOnlyList<int>? Heroes(string? encoded)
    {
        if (string.IsNullOrEmpty(encoded)) return null;
        string value;
        try { value = Encoding.ASCII.GetString(Convert.FromBase64String(encoded.Replace(' ', '+'))); }
        catch (FormatException) { return null; }
        var heroes = new List<int>();
        foreach (var part in value.Split(','))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var hero)) return null;
            heroes.Add(hero);
        }
        return heroes;
    }

    private static JsonObject Info(Account account, ZombieInfo info, long now) => Reply(now, new()
    {
        ["nextSeasonEndTime"] = info.Season.NextOpening,
        ["nextSeasonSchedulerStartTime"] = info.Season.NextSchedule,
        ["currentSeasonID"] = info.Season.Id,
        ["checkSeasonPlay"] = info.Season.Playing ? 2 : 1,
        ["skillLockID"] = info.SkillLock,
        ["seasonUpgradeType"] = new JsonArray(info.Upgrades.Select(upgrade => (JsonNode)new JsonObject
            { ["upgradeType"] = upgrade.Type, ["upgradeId"] = upgrade.Id }).ToArray()),
        ["myRankInfo"] = new JsonObject { ["score"] = info.Rank?.Standing.Score ?? 0,
            ["rank"] = info.Rank?.Rank ?? 0, ["step"] = info.Rank?.Standing.ScoreStep ?? 0 },
        ["seasonReward"] = new JsonObject { ["rewardId"] = info.PreviousAward?.Prize ?? 0, ["rank"] = info.PreviousAward?.Rank ?? 0 },
        ["topClearStep"] = info.HighestStep,
        ["achievement"] = Achievements(info.Objectives),
        ["unreadMailCount"] = MailboxService.Count(account, now),
        ["ugi"] = CurrencyChanges.Project(account),
    });

    private static JsonObject Finish(Account account, ZombieScore score, long now)
    {
        var desc = new JsonObject { ["step"] = score.Step, ["score"] = score.Score, ["topScore"] = score.Top,
            ["killCount"] = score.Kills, ["achievement"] = Achievements(score.Objectives), ["ugi"] = CurrencyChanges.Project(account) };
        if (score.Score > 0)
        {
            desc["defaultScore"] = score.Base;
            desc["heroSurviveScore"] = score.Survivors;
            desc["normalKillScore"] = score.Normal;
            desc["largeKillScore"] = score.Large;
            desc["eliteKillScore"] = score.Elite;
        }
        if (score.Ticket is { } ticket)
        {
            desc["autoRunCount"] = score.AutoAttempt;
            desc["ticketInfo"] = new JsonObject { ["isn"] = ticket.InstanceId, ["qty"] = ticket.Quantity };
        }
        return Reply(now, desc);
    }

    private static JsonObject Claim(Account account, ZombieClaim result, long now) => Reply(now, new()
    {
        ["completeAchievementIDlist"] = string.Join(',', result.Ids),
        ["attachedItemList"] = RewardRows(result.Rewards),
        ["updateItemList"] = new JsonArray(result.Items.Select(InventoryChanges.ProjectItem).ToArray()),
        ["achievement"] = Achievements(result.Progress),
        ["isSendMail"] = 0,
        ["unreadMailCount"] = MailboxService.Count(account, now),
        ["ugi"] = CurrencyChanges.Project(account),
    });

    private static JsonArray Achievements(IEnumerable<ZombieObjectiveProgress> rows) => new(rows.Select(row =>
        (JsonNode)new JsonObject { ["achID"] = row.Id, ["acc"] = row.Count, ["state"] = row.State }).ToArray());

    private static JsonArray Ranks(IEnumerable<ZombieRank> rows) => new(rows.Select(row => (JsonNode)new JsonObject
    {
        ["rank"] = row.Rank, ["uID"] = row.Standing.AccountId, ["seasonScore"] = row.Standing.Score,
        ["seasonStep"] = row.Standing.ScoreStep,
        ["nickName"] = row.Profile is { } profile
            ? PlayerProfile.EncodeNickname(profile.Nickname) : PlayerProfile.EncodedNickname(row.Standing.AccountId, null),
        ["repHeroId"] = row.Profile?.Representative ?? row.Standing.Representative, ["repIconId"] = row.Profile?.Icon ?? 0,
        ["allianceName"] = "", ["wdwStatus"] = 0,
    }).ToArray());

    private static JsonObject RankUser(ZombieRankDetail? detail, long now)
    {
        var standing = detail?.Season;
        return Reply(now, new()
        {
            ["playInfo"] = new JsonObject { ["topScore"] = detail?.HistoricalScore ?? 0, ["topClearStep"] = detail?.HistoricalStep ?? 0,
                ["seasonScore"] = standing?.Score ?? 0, ["seasonStep"] = standing?.ScoreStep ?? 0 },
            ["zombieSurvivalHeroList"] = standing is null ? new JsonArray() : JsonNode.Parse(standing.Team),
        });
    }
}
