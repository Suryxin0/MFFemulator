using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class TimedActivityRequests(TimedActivityContent content, TimedActivities activities)
{
    internal Task<bool> RecordLoginAsync(Account account, AccountSession session, long now, CancellationToken token) =>
        activities.RecordLoginAsync(account, session, now, token);

    internal void WriteProgress(string operation, JsonObject desc, Account account, long now)
    {
        if (operation is "Login" or "RenewData")
        {
            var events = desc["events"] as JsonArray ?? new JsonArray();
            var existing = events.OfType<JsonObject>().Select(row => (int?)row["eventNo"]).ToHashSet();
            foreach (var instance in content.Active(now))
            {
                if (!existing.Add(instance.Id)) continue;
                var row = instance.Listing.DeepClone().AsObject();
                row["eventNo"] = instance.Id;
                row["eventType"] = instance.Kind;
                row["sTime"] = instance.Start;
                row["eTime"] = instance.End;
                events.Add(row);
            }
            if (events.Parent is null) desc["events"] = events;
        }
        if (operation == "Login")
        {
            if (desc["achievementList"] is not JsonObject list) desc["achievementList"] = list = new JsonObject();
            if (list["progressList"] is not JsonArray progress) list["progressList"] = progress = new JsonArray();
            activities.Project(account, now, progress, list["completeList"] as JsonArray, list["completeNotUsingList"] as JsonArray);
        }
        else if (operation == "GetAchievementList" && desc["achievement"] is JsonArray progress)
            activities.Project(account, now, progress);
    }

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        var fingerprint = fields.ContainsKey("cKey") ? $"{operation}:{MutationFingerprint.For(fields)}" : null;
        if (operation == "GetAchievementReward")
        {
            if (!Number(fields, "achievementID", out var id) || !content.HasSingleClaim(id))
                return Task.FromResult<JsonObject?>(null);
            return activities.ClaimAsync(session, 0, 21, [id], fingerprint, DailyAchievementRequests.SingleTimedClaim, token);
        }
        if (!Number(fields, "eNo", out var eventId)) return Task.FromResult<JsonObject?>(null);
        var raid = operation == "GetWorldBossEventMissionReward";
        var ids = raid ? DailyAchievementRequests.DecodeIds(fields.GetValueOrDefault("achieveID")) : null;
        if (raid && ids is null) return Task.FromResult<JsonObject?>(null);
        return activities.ClaimAsync(session, eventId, raid ? 60 : null, ids, fingerprint, Claimed, token);
    }

    private static JsonObject Claimed(Account account, TimedActivityClaim claim, long now)
    {
        var serials = claim.ItemSerials.ToHashSet();
        return Reply(now, new JsonObject
        {
            ["achievement"] = new JsonArray(),
            ["completeAchievementIDList"] = new JsonArray(claim.Ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["attachedItemList"] = RewardRows(claim.Rewards),
            ["updateItemList"] = new JsonArray(account.Items.Where(item => serials.Contains(item.InstanceId))
                .Select(item => (JsonNode?)InventoryChanges.ProjectItem(item)).ToArray()),
            ["isSendMail"] = claim.SentMail ? 1 : 0,
            ["ugi"] = CurrencyChanges.Project(account),
        });
    }
}
