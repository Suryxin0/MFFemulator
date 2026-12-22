using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record TimedActivityClaim(int[] Ids, WarReward[] Rewards, long[] ItemSerials, bool SentMail, long? DayEnd = null)
{
    internal static TimedActivityClaim Empty { get; } = new([], [], [], false);
}

public sealed class TimedActivities(TimedActivityContent content, IGameAccountStore game, IAccountReceiptStore accounts,
    RewardInventory inventory, MailboxService mailbox)
{
    private const string ProgressField = "timedActivityProgress";
    private const int LoginActivity = 61;
    private const int CompleteGroupTask = 31;

    public async Task<bool> RecordLoginAsync(Account account, AccountSession session, long now, CancellationToken token)
    {
        var saved = Read(account);
        if (!content.Active(now).Any(instance => instance.Tasks.Any(task =>
            task.Activity == LoginActivity && Get(saved, instance, task, now) is null))) return false;
        return await game.ExecuteAsync(session, (profile, time) =>
        {
            var ledger = Read(profile);
            var changed = false;
            foreach (var instance in content.Active(time))
                foreach (var task in instance.Tasks.Where(task => task.Activity == LoginActivity))
                {
                    if (Get(ledger, instance, task, time) is not null) continue;
                    Set(ledger, instance, task, time, task.Goal, 1);
                    changed = true;
                }
            if (changed) AccountProgressFragments.Save(profile, ProgressField, ledger);
            return new JsonObject();
        }, token) is not null;
    }

    public static void ApplyEvents(Account account, TimedActivityContent content, long now, JsonObject? reply = null)
    {
        if (account.TimedActivityEventsApplied || account.DailyAchievementEvents.Count == 0 && account.AchievementEvents.Count == 0)
            return;
        account.TimedActivityEventsApplied = true;
        var ledger = Read(account);
        var updated = new List<JsonObject>();
        foreach (var instance in content.Active(now))
        {
            var completed = 0;
            foreach (var task in instance.Tasks)
            {
                if (task.Activity == CompleteGroupTask) continue;
                var state = Get(ledger, instance, task, now);
                var previous = (int?)state?["acc"] ?? 0;
                if (previous >= task.Goal || (int?)state?["state"] == 2 || !IsUnlocked(ledger, instance, task, now)) continue;
                var amount = EventDelta(account, task);
                if (amount <= 0) continue;
                var current = (int)Math.Min(task.Goal, previous + Math.Min(amount, task.Goal));
                if (task.Daily && current == task.Goal) completed++;
                var row = Set(ledger, instance, task, now, current, current == task.Goal ? 1 : 0);
                updated.Add(row.DeepClone().AsObject());
            }
            if (completed == 0) continue;
            foreach (var task in instance.Tasks.Where(task => task.Activity == CompleteGroupTask && task.Value1 == instance.TaskGroup))
            {
                var state = Get(ledger, instance, task, now);
                var previous = (int?)state?["acc"] ?? 0;
                if (previous >= task.Goal || (int?)state?["state"] == 2) continue;
                var count = Math.Min(task.Goal, checked(previous + completed));
                var row = Set(ledger, instance, task, now, count, count == task.Goal ? 1 : 0);
                updated.Add(row.DeepClone().AsObject());
            }
        }
        if (updated.Count == 0) return;
        AccountProgressFragments.Save(account, ProgressField, ledger);
        if (reply?["desc"] is not JsonObject desc) return;
        if (desc["achievement"] is null) desc["achievement"] = new JsonArray();
        if (desc["achievement"] is JsonArray rows)
            foreach (var row in updated) rows.Add(row);
    }

    internal static JsonObject RefreshReplay(Account account, TimedActivityContent content, long now, JsonObject reply)
    {
        if (reply["desc"]?["achievement"] is not JsonArray rows) return reply;
        var ids = rows.OfType<JsonObject>().Select(row => (int?)row["achID"] ?? 0)
            .Where(content.TaskIds.Contains).ToHashSet();
        if (ids.Count == 0) return reply;
        var ledger = Read(account);
        var current = content.Active(now).SelectMany(instance => instance.Tasks.Where(task => ids.Contains(task.Id))
            .Select(task => Get(ledger, instance, task, now))).OfType<JsonObject>()
            .ToDictionary(row => (int)row["achID"]!);
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (rows[i] is not JsonObject row || (int?)row["achID"] is not { } id || !ids.Contains(id)) continue;
            if (current.TryGetValue(id, out var state)) rows[i] = state.DeepClone();
            else rows.RemoveAt(i);
        }
        return reply;
    }

    public void Project(Account account, long now, JsonArray entries, JsonArray? complete = null, JsonArray? retired = null)
    {
        RemoveControlledRows(entries, row => row is JsonObject entry ? (int?)entry["achID"] : null);
        if (complete is not null) RemoveControlledRows(complete, ReadId);
        if (retired is not null) RemoveControlledRows(retired, ReadId);
        var ledger = Read(account);
        foreach (var instance in content.Active(now))
            foreach (var task in instance.Tasks)
                if (Get(ledger, instance, task, now) is { } state)
                    entries.Add(state.DeepClone());
    }

    public Task<JsonObject?> ClaimAsync(AccountSession session, int eventId, int? kind, int[]? ids, string? fingerprint,
        Func<Account, TimedActivityClaim, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancellation) =>
        {
            var instance = eventId == 0 && ids is [var id] ? content.FindSingleClaim(id, now) : content.FindActive(eventId, now);
            if (instance is null || (kind is { } expected ? instance.Kind != expected : instance.Kind is not (21 or 59)))
                return respond(account, TimedActivityClaim.Empty, now);

            var key = fingerprint is null ? null : FormattableString.Invariant(
                $"timed-activity:{instance.Id}:{instance.Start}:{fingerprint}");
            if (key is not null && await receipts.FindAsync(key, cancellation) is { } previous)
            {
                var saved = JsonSerializer.Deserialize<TimedActivityClaim>(previous.ValueJson)!;
                return respond(account, saved.DayEnd is { } end && end != DailyAchievements.NextReset(now)
                    ? TimedActivityClaim.Empty : saved, now);
            }

            var ledger = Read(account);
            var claimed = new List<int>();
            var rewards = new List<WarReward>();
            var items = new HashSet<long>();
            var mail = false;
            var daily = false;
            foreach (var task in instance.Tasks)
            {
                if (ids is not null && !ids.Contains(task.Id) ||
                    (int?)Get(ledger, instance, task, now)?["state"] != 1 || !task.Rewards.All(CanGrant)) continue;
                Set(ledger, instance, task, now, task.Goal, 2);
                daily |= task.Daily;
                claimed.Add(task.Id);
                foreach (var reward in task.Rewards)
                {
                    if (reward.Type is 300 or 307)
                    {
                        mailbox.QueueAchievementReward(account, now, Mail(reward));
                        mail = true;
                    }
                    else
                        foreach (var item in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
                            items.Add(item.InstanceId);
                    rewards.Add(reward);
                }
            }
            if (claimed.Count > 0) AccountProgressFragments.Save(account, ProgressField, ledger);
            var claim = new TimedActivityClaim(claimed.ToArray(), rewards.ToArray(), items.ToArray(), mail,
                daily ? DailyAchievements.NextReset(now) : null);
            if (key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = JsonSerializer.Serialize(claim) });
            return respond(account, claim, now);
        }, token);

    private static JsonObject Read(Account account) =>
        AccountProgressFragments.Read(account, ProgressField)?.AsObject() ?? new JsonObject();

    private static JsonObject? Get(JsonObject ledger, TimedActivityDefinition instance, TimedActivityTask task, long now) =>
        ledger[PeriodKey(instance, task, now)]?[task.Id.ToString(CultureInfo.InvariantCulture)] as JsonObject;

    private static JsonObject Set(JsonObject ledger, TimedActivityDefinition instance, TimedActivityTask task, long now, int count, int state)
    {
        var period = PeriodKey(instance, task, now);
        if (ledger[period] is not JsonObject progress) ledger[period] = progress = new JsonObject();
        var key = task.Id.ToString(CultureInfo.InvariantCulture);
        if (progress[key] is not JsonObject row) progress[key] = row = new JsonObject { ["achID"] = task.Id };
        row["acc"] = count;
        row["state"] = state;
        return row;
    }

    private static string PeriodKey(TimedActivityDefinition instance, TimedActivityTask task, long now) =>
        task.Daily ? FormattableString.Invariant($"{instance.Id}:{instance.Start}:{DailyAchievements.NextReset(now)}") :
            FormattableString.Invariant($"{instance.Id}:{instance.Start}");

    private static bool IsUnlocked(JsonObject ledger, TimedActivityDefinition instance, TimedActivityTask task, long now) =>
        task.Prerequisite == 0 || instance.Tasks.FirstOrDefault(row => row.Id == task.Prerequisite) is { } required &&
        (int?)Get(ledger, instance, required, now)?["state"] == 2;

    private static long EventDelta(Account account, TimedActivityTask task)
    {
        var total = task.Value1 is 0 or 99999 && task.Value2 is 0 or 99999
            ? account.DailyAchievementEvents.GetValueOrDefault((DailyAchievementActivity)task.Activity) : 0;
        foreach (var (recorded, amount) in account.AchievementEvents)
            if ((int)recorded.Activity == task.Activity && Matches(task.Value1, recorded.Value1) &&
                Matches(task.Value2, recorded.Value2)) total = checked(total + amount);
        return total;
    }

    private static bool Matches(int expected, int? actual) => expected is 0 or 99999 || expected == actual;

    private void RemoveControlledRows(JsonArray rows, Func<JsonNode?, int?> select)
    {
        for (var i = rows.Count - 1; i >= 0; i--)
            if (select(rows[i]) is { } id && content.TaskIds.Contains(id))
                rows.RemoveAt(i);
    }

    private static int? ReadId(JsonNode? row) => row is JsonValue value && value.TryGetValue<int>(out var id) ? id : null;

    private bool CanGrant(WarReward reward) => reward.Type is 300 or 307
        ? mailbox.SupportsShopReward(Mail(reward)) : inventory.CanGrantFixed(reward.Type, reward.Value);

    private static MailReward Mail(WarReward reward) => new(reward.Type, reward.Value, reward.Quantity);
}
