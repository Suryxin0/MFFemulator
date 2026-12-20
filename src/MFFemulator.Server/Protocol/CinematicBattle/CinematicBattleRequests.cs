using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.CinematicBattle;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class CinematicBattleRequests(CinematicBattleService battle, IGameAccountStore accounts,
    StartupResponses startup)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        if (operation == "GetCinematicBattleInfo") return accounts.ExecuteAsync<JsonObject>(session, Info, token);
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        if (operation == "FinishCinematicBattle")
        {
            if (!fields.TryGetValue("gameKey", out var gameKey) || !Number(fields, "finishType", out var result) ||
                Long(fields, "bScore") is not { } combatScore) return Task.FromResult<JsonObject?>(null);
            return battle.FinishAsync(session, new(gameKey, result == 1, combatScore,
                Number(fields, "clearTime", out var seconds) ? seconds : null,
                Long(fields, "remainHP"), Long(fields, "totalHP"),
                Number(fields, "totalAttackedCount", out var hits) ? hits : null,
                Counts(fields, "data", "mob"), Counts(fields, "saData", "skill"), Counts(fields, "stdData", "skill"),
                Counts(fields, "mtdData", "mobID")), Finished, token);
        }

        if (!Number(fields, "stageID", out var stage) || !battle.HasStage(stage))
            return Task.FromResult<JsonObject?>(null);
        if (operation == "ViewCinematicBattleRank")
            return RankAsync(session, stage, token);
        return operation switch
        {
            "EnterCinematicBattle" => battle.EnterAsync(session, stage, fingerprint, Entered, token),
            "StartCinematicBattle" => battle.StartAsync(session, stage, fingerprint,
                (_, key, now) => Reply(now, new() { ["gameKey"] = key }), token),
            _ => Task.FromResult<JsonObject?>(null),
        };
    }

    private async Task<JsonObject?> RankAsync(AccountSession session, int stage, CancellationToken token)
    {
        var result = await battle.RankAsync(session, stage, token);
        return result is null ? null : Reply(result.Now, new()
        {
            ["topRank"] = new JsonArray(result.Top.Select(row => (JsonNode)new JsonObject
            {
                ["uID"] = row.Player.AccountId,
                ["nick"] = PlayerProfile.EncodeNickname(row.Player.Nickname),
                ["repHeroId"] = row.Player.RepresentativeHero, ["repIconId"] = row.Player.RepresentativeIcon,
                ["rank"] = row.Rank, ["score"] = row.Player.Score,
            }).ToArray()),
            ["myRank"] = PersonalRank(result.Rank, result.Score),
        });
    }

    private JsonObject Info(Account account, long now)
    {
        var baseline = startup.Copy("Login2", now)["desc"]!;
        var desc = new JsonObject { ["cinematicRewardList"] = battle.ProjectRewards(account, now) };
        foreach (var key in new[] { "cbHardYN", "cbGoodsList", "cbLabel" })
            if (baseline[key] is { } value) desc[key] = value.DeepClone();
        return Reply(now, desc);
    }

    private static JsonObject Entered(Account account, JsonObject? hero, long now)
    {
        var desc = new JsonObject();
        if (hero is not null)
        {
            desc["newHeroInfo"] = hero;
            if (account.Progress.SingleOrDefault(row => row.Name == "aro") is { } agent)
                desc["aro"] = JsonNode.Parse(agent.ValueJson);
        }
        return Reply(now, desc);
    }

    private static JsonObject Finished(Account account, CinematicBattleResult result, long now)
    {
        var desc = new JsonObject
        {
            ["bScore"] = result.BattleScore, ["gScore"] = result.GrowthScore,
            ["cinematicRewardList"] = result.RewardView,
            ["rewardList"] = Rewards(result.DailyRewards), ["bonusRewardList"] = Rewards(result.BonusRewards),
            ["unreadMailCount"] = MailboxService.Count(account, now),
            ["myRank"] = PersonalRank(result.Rank, result.BestScore),
        };
        StageCollectionRequests.WriteDrop(desc, result.Collection);
        return Reply(now, desc);
    }

    private static JsonArray Rewards(IEnumerable<ShopReward> rewards) =>
        new(rewards.Select(reward => (JsonNode)new JsonObject
        {
            ["type"] = reward.Type, ["value"] = reward.Value, ["qty"] = reward.Quantity, ["hl"] = reward.Highlight,
            ["cx"] = 0, ["jp"] = reward.Jackpot, ["ahgi"] = 0,
        }).ToArray());

    private static JsonObject PersonalRank(int rank, long score) => new() { ["rank"] = rank, ["score"] = score };

    private static long? Long(IReadOnlyDictionary<string, string> fields, string key) =>
        long.TryParse(fields.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value : null;

    private static Dictionary<int, int>? Counts(IReadOnlyDictionary<string, string> fields, string parameter, string key)
    {
        if (!fields.TryGetValue(parameter, out var encoded)) return null;
        try
        {
            using var payload = JsonDocument.Parse(Convert.FromBase64String(encoded.Replace(' ', '+')));
            if (payload.RootElement.ValueKind != JsonValueKind.Object ||
                !payload.RootElement.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String) return null;
            var counts = new Dictionary<int, int>();
            var text = value.GetString();
            if (string.IsNullOrEmpty(text)) return counts;
            var entries = text.Split('-');
            if (entries.Length % 2 != 0) return null;
            for (var index = 0; index < entries.Length; index += 2)
            {
                if (!int.TryParse(entries[index], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                    !int.TryParse(entries[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var count) ||
                    !counts.TryAdd(id, count)) return null;
            }
            return counts;
        }
        catch (FormatException) { return null; }
        catch (JsonException) { return null; }
    }
}
