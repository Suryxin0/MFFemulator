using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class DailyAchievementRequests(DailyAchievements achievements)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        int[]? selected;
        switch (operation)
        {
            case "GetAchievementReward" when Number(fields, "achievementID", out var id) && achievements.KnownIds.Contains(id):
                selected = [id];
                break;
            case "GetAchievementDailyRewardAll":
                selected = null;
                break;
            case "GetAchievementCategoryRewardAll" when Number(fields, "categoryID", out var category) &&
                category == DailyAchievements.Category && DecodeIds(fields.GetValueOrDefault("achievementIDList")) is { } ids:
                selected = ids;
                break;
            default:
                return Task.FromResult<JsonObject?>(null);
        }
        var fingerprint = fields.ContainsKey("cKey") ? $"{operation}:{MutationFingerprint.For(fields)}" : null;
        return achievements.ClaimAsync(session, selected, fingerprint,
            (account, receipt, now) => Claimed(account, receipt, now, operation == "GetAchievementReward"), token);
    }

    public void WriteProgress(string operation, JsonObject desc, Account account, long now)
    {
        if (operation == "Login" && desc["achievementList"] is JsonObject list)
        {
            if (list["progressList"] is not JsonArray progress) list["progressList"] = progress = new JsonArray();
            MergeProgress(progress, achievements.Progress(account, now));
            foreach (var bucket in new[] { "completeList", "completeNotUsingList" })
                if (list[bucket] is JsonArray done)
                    for (var i = done.Count - 1; i >= 0; i--)
                        if ((int?)done[i] is int id && achievements.KnownIds.Contains(id)) done.RemoveAt(i);
        }
        else if (operation == "GetAchievementList")
        {
            if (desc["achievement"] is not JsonArray progress) desc["achievement"] = progress = new JsonArray();
            MergeProgress(progress, achievements.Progress(account, now));
        }
    }

    private void MergeProgress(JsonArray target, DailyAchievementProgress[] progress)
    {
        for (var i = target.Count - 1; i >= 0; i--)
            if (target[i] is JsonObject row && (int?)row["achID"] is int id && achievements.KnownIds.Contains(id))
                target.RemoveAt(i);
        foreach (var row in progress)
            target.Add(new JsonObject { ["achID"] = row.Id, ["acc"] = row.Count, ["state"] = row.State });
    }

    private JsonObject Claimed(Account account, DailyAchievementClaim receipt, long now, bool single)
    {
        var profile = JsonNode.Parse(account.Progress.Single(row => row.Name == "accountInfo").ValueJson)!;
        var balances = CurrencyChanges.Project(account);
        var desc = new JsonObject
        {
            ["shieldLevel"] = profile["sLv"]?.DeepClone(), ["shieldExp"] = profile["sExp"]?.DeepClone(),
            ["energy"] = balances["ge"]?.DeepClone(), ["maxEnergy"] = balances["gmaxE"]?.DeepClone(),
            ["energyChargeTime"] = balances["geCTime"]?.DeepClone(),
            ["coin"] = balances["gcoin"]?.DeepClone(), ["ugi"] = balances,
            ["isSendMail"] = 0, ["attachedItemList"] = RewardRows(receipt.Rewards),
        };
        foreach (var name in new[] { "achievementPoint", "achievementLv", "achievementRewardedLv", "friendshipPoint", "arenaTrophy", "chaoticStone" })
            if (profile[name] is { } value) desc[name] = value.DeepClone();
        if (single && receipt.Ids.Length > 0) desc["completeAchievementID"] = receipt.Ids[0];
        if (!single) desc["completeAchievementIDlist"] = string.Join(',', receipt.Ids);
        WriteProgress("GetAchievementList", desc, account, now);
        return Reply(now, desc);
    }

    private static int[]? DecodeIds(string? encoded)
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
