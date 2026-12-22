using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class DailyAchievementRequests(DailyAchievements achievements, Achievements milestones)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        var fingerprint = fields.ContainsKey("cKey") ? $"{operation}:{MutationFingerprint.For(fields)}" : null;
        int[]? selected;
        var single = operation == "GetAchievementReward";
        switch (operation)
        {
            case "GetAchievementReward" when Number(fields, "achievementID", out var id) && achievements.KnownIds.Contains(id):
                selected = [id];
                break;
            case "GetAchievementDailyRewardAll":
                selected = null;
                break;
            case "GetAchievementCategoryRewardAll" when Number(fields, "categoryID", out var category) &&
                DecodeIds(fields.GetValueOrDefault("achievementIDList")) is { } ids:
                if (category != DailyAchievements.Category)
                    return milestones.ClaimAsync(session, ids, category, fingerprint,
                        (account, reward, now) => Claimed(account, reward, now, false), token);
                selected = ids;
                break;
            case "GetAchievementReward" when Number(fields, "achievementID", out var id) && milestones.Knows(id):
                return milestones.ClaimAsync(session, [id], null, fingerprint,
                    (account, reward, now) => Claimed(account, reward, now, true), token);
            case "GetAchievementLevelReward":
                return milestones.ClaimLevelsAsync(session, fingerprint,
                    (account, reward, now) => Claimed(account, reward, now, true), token);
            default:
                return Task.FromResult<JsonObject?>(null);
        }
        return achievements.ClaimAsync(session, selected, fingerprint,
            (account, receipt, now) =>
            {
                var weekly = receipt.Weekly;
                return Claimed(account, new(receipt.Ids.Concat(weekly?.Ids ?? []).ToArray(),
                    receipt.Rewards.Concat(weekly?.Rewards ?? []).ToArray(), weekly?.ItemSerials ?? [],
                    weekly?.SentMail ?? false, null), now, single);
            }, token, operation == "GetAchievementDailyRewardAll");
    }

    public void WriteProgress(string operation, JsonObject desc, Account account, long now)
    {
        if (operation is "Login" or "RenewData")
        {
            desc["nextMidnight"] = DailyAchievements.NextReset(now);
            desc["nextWeeklyResetTime"] = GameCalendar.NextWeeklyReset(now);
        }
        if (operation == "Login" && desc["achievementList"] is JsonObject list)
        {
            if (list["progressList"] is not JsonArray progress) list["progressList"] = progress = new JsonArray();
            MergeProgress(progress, achievements.Progress(account, now));
            milestones.Project(account, now, progress);
            foreach (var bucket in new[] { "completeList", "completeNotUsingList" })
                if (list[bucket] is JsonArray done)
                    for (var i = done.Count - 1; i >= 0; i--)
                        if ((int?)done[i] is int id && (achievements.KnownIds.Contains(id) || milestones.IsWeekly(id)))
                            done.RemoveAt(i);
        }
        else if (operation == "GetAchievementList")
        {
            if (desc["achievement"] is not JsonArray progress) desc["achievement"] = progress = new JsonArray();
            MergeProgress(progress, achievements.Progress(account, now));
            milestones.Project(account, now, progress);
        }
    }

    public void WriteDimensionRewardProgress(JsonObject desc, Account account, long now)
    {
        if (desc["achievement"] is not JsonArray progress) desc["achievement"] = progress = new JsonArray();
        foreach (var row in achievements.Progress(account, now, DailyAchievementActivity.DimensionRewardClaimed))
            progress.Add(ProgressRow(row));
        milestones.ProjectWeekly(account, now, progress);
    }

    private void MergeProgress(JsonArray target, DailyAchievementProgress[] progress)
    {
        for (var i = target.Count - 1; i >= 0; i--)
            if (target[i] is JsonObject row && (int?)row["achID"] is int id && achievements.KnownIds.Contains(id))
                target.RemoveAt(i);
        foreach (var row in progress)
            target.Add(ProgressRow(row));
    }

    private static JsonObject ProgressRow(DailyAchievementProgress row) =>
        new() { ["achID"] = row.Id, ["acc"] = row.Count, ["state"] = row.State };

    private JsonObject Claimed(Account account, AchievementClaim receipt, long now, bool single)
    {
        var reply = RewardReply(account, receipt, now, single);
        WriteProgress("GetAchievementList", reply["desc"]!.AsObject(), account, now);
        return reply;
    }

    internal static JsonObject SingleTimedClaim(Account account, TimedActivityClaim claim, long now)
    {
        var reply = RewardReply(account, new(claim.Ids, claim.Rewards, claim.ItemSerials, claim.SentMail, null), now, true);
        reply["desc"]!["achievement"] = new JsonArray();
        return reply;
    }

    private static JsonObject RewardReply(Account account, AchievementClaim receipt, long now, bool single)
    {
        var profile = JsonNode.Parse(account.Progress.Single(row => row.Name == "accountInfo").ValueJson)!;
        var balances = CurrencyChanges.Project(account);
        var desc = new JsonObject
        {
            ["shieldLevel"] = profile["sLv"]?.DeepClone(), ["shieldExp"] = profile["sExp"]?.DeepClone(),
            ["energy"] = balances["ge"]?.DeepClone(), ["maxEnergy"] = balances["gmaxE"]?.DeepClone(),
            ["energyChargeTime"] = balances["geCTime"]?.DeepClone(),
            ["coin"] = balances["gcoin"]?.DeepClone(), ["ugi"] = balances,
            ["isSendMail"] = receipt.SentMail ? 1 : 0, ["attachedItemList"] = RewardRows(receipt.Rewards),
            ["unreadMailCount"] = MailboxService.Count(account, now),
        };
        foreach (var name in new[] { "achievementPoint", "achievementLv", "achievementRewardedLv", "friendshipPoint", "arenaTrophy", "chaoticStone" })
            if (profile[name] is { } value) desc[name] = value.DeepClone();
        if (single && receipt.Ids.Length > 0) desc["completeAchievementID"] = receipt.Ids[0];
        if (!single) desc["completeAchievementIDlist"] = string.Join(',', receipt.Ids);
        if (receipt.ItemSerials.Length > 0)
        {
            var serials = receipt.ItemSerials.ToHashSet();
            desc["updateItemList"] = new JsonArray(account.Items.Where(item => serials.Contains(item.InstanceId))
                .Select(item => (JsonNode?)InventoryChanges.ProjectItem(item)).ToArray());
        }
        return Reply(now, desc);
    }

    internal static int[]? DecodeIds(string? encoded)
    {
        if (encoded is null) return null;
        try
        {
            var entries = Encoding.ASCII.GetString(Convert.FromBase64String(encoded)).Split(',', StringSplitOptions.RemoveEmptyEntries);
            var ids = new int[entries.Length];
            for (var i = 0; i < entries.Length; i++)
                if (!int.TryParse(entries[i], NumberStyles.None, CultureInfo.InvariantCulture, out ids[i])) return null;
            return ids;
        }
        catch (FormatException) { return null; }
    }
}
