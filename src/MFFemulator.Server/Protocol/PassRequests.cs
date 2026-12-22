using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class PassRequests(AccountAdministration accounts, FuturePassService future, WeeklyPassService weekly)
{
    public async Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        long now, CancellationToken token)
    {
        if (operation is "GetFuturePassInfo" or "GetWeeklyPassInfo")
        {
            var account = await accounts.LoadGameAccountAsync(session, token);
            if (account is null) return null;
            if (operation == "GetFuturePassInfo")
            {
                var details = future.Details(account, now);
                details["ugi"] = CurrencyChanges.Project(account);
                return Reply(now, details);
            }
            return Reply(now, new JsonObject
            {
                ["userWeeklyPassInfo"] = weekly.Info(account, now),
                ["achievement"] = Achievements(weekly.Progress(account, now)),
                ["nslc"] = new JsonArray(),
            });
        }

        var fingerprint = fields.ContainsKey("cKey") ? $"{operation}:{MutationFingerprint.For(fields)}" : null;
        return operation switch
        {
            "GetFuturePassReward" when Number(fields, "step", out var step) =>
                await future.ExecuteAsync(session, false, step, fingerprint, FutureClaim, token),
            "GetFuturePassRewardAll" => await future.ExecuteAsync(session, false, null, fingerprint, FutureClaim, token),
            "BuyFuturePassStep" when Number(fields, "targetStep", out var target) =>
                await future.ExecuteAsync(session, true, target, fingerprint, FutureClaim, token),
            "GetWeeklyPassAchievementReward" when Decode(fields.GetValueOrDefault("achieveID")) is { } achievements =>
                await weekly.ClaimAsync(session, true, achievements, fingerprint,
                    (account, result, at) => WeeklyClaim(account, result, at, true), token),
            "GetWeeklyPassStepReward" when Decode(fields.GetValueOrDefault("step")) is { } steps =>
                await weekly.ClaimAsync(session, false, steps, fingerprint,
                    (account, result, at) => WeeklyClaim(account, result, at, false), token),
            _ => null,
        };
    }

    public void WriteProgress(string operation, JsonObject desc, Account account, long now)
    {
        if (operation == "Login" && future.Info(account, now) is { Count: > 0 } futureInfo)
            desc["futurePassInfo"] = futureInfo;
        if (operation is "SyncData" or "RenewData" && weekly.Info(account, now) is { Count: > 0 } weeklyInfo)
            desc["userWeeklyPassInfo"] = weeklyInfo;
    }

    private static JsonObject FutureClaim(Account account, FuturePassClaim result, long now)
    {
        var desc = result.Info;
        WriteRewards(desc, account, result.Items, result.Mailed, now);
        desc["attachedItemList"] = new JsonArray(result.Rewards.Select(row => (JsonNode)new JsonObject
        {
            ["type"] = row.Reward.Type, ["value"] = row.Reward.Value, ["qty"] = row.Reward.Quantity,
            ["id"] = row.Id, ["hl"] = row.Reward.Highlight, ["orderID"] = 0,
        }).ToArray());
        return Reply(now, desc);
    }

    private static JsonObject WeeklyClaim(Account account, WeeklyPassClaim result, long now, bool mission)
    {
        var desc = new JsonObject { ["userWeeklyPassInfo"] = result.Info };
        if (mission)
        {
            desc["completeAchievementIDList"] = Ids(result.Ids);
            desc["addPoint"] = result.Points;
        }
        else
        {
            WriteRewards(desc, account, result.Items, result.Mailed, now);
            desc["rewardStepList"] = Ids(result.Ids);
            desc["attachedItemList"] = RewardRows(result.Rewards.Select(row => new WarReward(row.Type, row.Value, row.Quantity)));
        }
        return Reply(now, desc);
    }

    private static JsonArray Achievements(IEnumerable<WeeklyPassProgress> progress) =>
        new(progress.Select(row => (JsonNode)new JsonObject { ["achID"] = row.Id, ["acc"] = row.Count, ["state"] = row.State }).ToArray());

    private static JsonArray Ids(IEnumerable<int> ids) => new(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());

    private static void WriteRewards(JsonObject desc, Account account, IReadOnlyList<AccountItem> items, bool mailed, long now)
    {
        desc["ugi"] = CurrencyChanges.Project(account);
        desc["isSendMail"] = mailed ? 1 : 0;
        desc["unreadMailCount"] = MailboxService.Count(account, now);
        desc["updateItemList"] = new JsonArray(items.Select(item => (JsonNode?)InventoryChanges.ProjectItem(item)).ToArray());
    }

    private static int[]? Decode(string? encoded)
    {
        if (encoded is null) return null;
        try
        {
            var parts = Encoding.ASCII.GetString(Convert.FromBase64String(encoded)).Split(',', StringSplitOptions.RemoveEmptyEntries);
            var result = new int[parts.Length];
            for (var i = 0; i < parts.Length; i++)
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out result[i])) return null;
            return result;
        }
        catch (FormatException) { return null; }
    }
}
