using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record MonthlyAttendance(int Group, int Count);
public sealed record DirectAttendanceClaim(WarReward[] Rewards, long[] ChangedItems, bool Mailed);

public sealed class AttendanceService(IAccountReceiptStore accounts, SessionActivityContent content, MailboxService mailbox,
    RewardInventory inventory)
{
    private const string MonthlyField = "monthlyAttendance";
    private const string DirectField = "daInfo";
    private static readonly DirectAttendanceClaim NoClaim = new([], [], false);

    public MonthlyAttendance Monthly(Account account) =>
        AccountProgressFragments.Read(account, MonthlyField) is JsonObject history && (int?)history["count"] is int count
            ? new((int?)history["group"] ?? content.MonthlyGroup, count) : new(content.MonthlyGroup, 0);

    public Task<JsonObject?> RefreshAsync(AccountSession session, Func<Account, MonthlyAttendance, long, JsonObject> project,
        CancellationToken token) => accounts.ExecuteGrowthAsync<JsonObject>(session, (account, _, now, _) =>
        {
            var saved = AccountProgressFragments.Read(account, MonthlyField)?.AsObject() ?? new JsonObject();
            var group = (int?)saved["group"] ?? content.MonthlyGroup;
            var count = (int?)saved["count"] ?? 0;
            var day = ShopService.ResetDay(now);
            if ((long?)saved["dayEnd"] is not { } stamped || stamped < day)
            {
                if (!content.Attendance.TryGetValue(group, out var rewards) || group != content.MonthlyGroup ||
                    count < 0 || count > rewards.Count)
                    return Task.FromResult<JsonObject?>(project(account, new(group, count), now));
                var next = count % rewards.Count + 1;
                var reward = rewards[next];
                if (!mailbox.QueueAttendanceReward(account, now, Mail(reward)))
                    return Task.FromResult<JsonObject?>(null);

                saved["group"] = group;
                saved["count"] = count = next;
                saved["dayEnd"] = day;
                AccountProgressFragments.Save(account, MonthlyField, saved);
            }
            return Task.FromResult<JsonObject?>(project(account, new(group, count), now));
        }, token);

    public static JsonObject? Direct(Account account) => AccountProgressFragments.Read(account, DirectField) as JsonObject;

    public Task<JsonObject?> ClaimAsync(AccountSession session, int group, int count, string? fingerprint,
        Func<Account, DirectAttendanceClaim, long, JsonObject> project, CancellationToken token) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancel) =>
        {
            var key = fingerprint is null ? null : $"directAttendance:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancel) is { } previous)
                return project(account, JsonSerializer.Deserialize<DirectAttendanceClaim>(previous.ValueJson)!, now);

            if (Direct(account) is not { } direct || (int?)direct["directAttendanceID"] != group ||
                group == content.MonthlyGroup || !content.Attendance.TryGetValue(group, out var rewards) ||
                !rewards.TryGetValue(count, out var reward) || (int?)direct["directAttendanceCount"] is not int reached ||
                (string?)direct["directAttendanceReward"] is not { } taken ||
                (long?)direct["directAttendanceRewardTime"] is null)
                return null;
            var entry = count.ToString(CultureInfo.InvariantCulture);
            if (reached < count || taken.Split(',').Contains(entry))
                return project(account, NoClaim, now);

            var mailed = reward.Type is 300 or 307;
            long[] changed;
            if (mailed)
            {
                if (!mailbox.QueueAttendanceReward(account, now, Mail(reward))) return null;
                changed = [];
            }
            else
            {
                if (!inventory.CanGrantFixed(reward.Type, reward.Value)) return null;
                changed = inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity)
                    .Select(item => item.InstanceId).ToArray();
            }
            direct["directAttendanceReward"] = taken.Length == 0 ? entry : $"{taken},{entry}";
            direct["directAttendanceRewardTime"] = now;
            AccountProgressFragments.Save(account, DirectField, direct);
            var claim = new DirectAttendanceClaim([reward], changed, mailed);
            if (key is not null) receipts.Add(new HeroGrowthReceipt
            {
                RequestKey = key, ValueJson = JsonSerializer.Serialize(claim),
            });
            return project(account, claim, now);
        }, token);

    private static MailReward Mail(WarReward reward) => new(reward.Type, reward.Value, reward.Quantity);
}
