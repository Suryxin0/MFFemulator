using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record WeeklyPassClaim(JsonObject Info, WeeklyPassProgress[] Progress, int[] Ids,
    int Points, IReadOnlyList<ShopReward> Rewards, IReadOnlyList<AccountItem> Items, bool Mailed);
public sealed record WeeklyPassProgress(int Id, int Count, int State);

public sealed class WeeklyPassService(IAccountReceiptStore accounts, PassContent content,
    RewardInventory inventory, MailboxService mailbox)
{
    private const string Field = "localWeeklyPass";
    private sealed record Receipt(long WindowEnd, long Day, int[] Ids, int Points, ShopReward[] Rewards, long[] Items, bool Mailed);

    public JsonObject Info(Account account, long now)
    {
        var window = content.WeeklyAt(now) ??
            content.WeeklyWindows.Where(row => row.Starts <= now).MaxBy(row => row.Starts);
        var imported = AccountProgressFragments.Read(account, "userWeeklyPassInfo") as JsonObject;
        if (window is null || content.WeeklyAt(now) is null && (long?)imported?["passEndTime"] > window.Ends)
            return imported ?? new JsonObject();
        var state = Read(account, window);
        var info = state.DeepClone().AsObject();
        info.Remove("days");
        info["passID"] = window.Id;
        info["passEndTime"] = window.Ends;
        info["weeklyPassEndTime"] = window.WholeEnds;
        info["passPoint"] ??= 0;
        info["normalRewardStep"] ??= new JsonArray();
        info["addRewardStep"] ??= new JsonArray();
        return info;
    }

    public WeeklyPassProgress[] Progress(Account account, long now)
    {
        if (content.WeeklyAt(now) is not { } window || !Unlocked(account)) return [];
        var state = Read(account, window);
        var counts = Day(state, now);
        return Missions(window).Select(row =>
        {
            var record = counts[Key(row.Id)];
            var count = (int?)record?["count"] ?? 0;
            return new WeeklyPassProgress(row.Id, count, (bool?)record?["claimed"] == true ? 2 : count >= row.Goal ? 1 : 0);
        }).ToArray();
    }

    public static void Apply(Account account, PassContent content, long now)
    {
        if (account.DailyAchievementEvents.Count == 0 || content.WeeklyAt(now) is not { } window || !Unlocked(account, content)) return;
        var state = Read(account, window);
        var day = Day(state, now);
        var changed = false;
        foreach (var row in content.WeeklyMissions.Where(row => row.PassId == window.Id))
        {
            // Only implemented producers without an unresolved value condition are projected here.
            if (row.Value1 is not (0 or 99999) || row.Value2 is not (0 or 99999)) continue;
            var increment = account.DailyAchievementEvents.GetValueOrDefault((DailyAchievementActivity)row.Activity);
            if (increment <= 0) continue;
            var record = day[Key(row.Id)] as JsonObject ?? new JsonObject();
            var count = (int?)record["count"] ?? 0;
            if ((bool?)record["claimed"] == true || count >= row.Goal) continue;
            record["count"] = (int)Math.Min(checked((long)count + increment), row.Goal);
            if (record.Parent is null) day[Key(row.Id)] = record;
            changed = true;
        }
        if (!changed) return;
        SaveDay(state, day, now);
        Save(account, window, state);
    }

    public Task<JsonObject?> ClaimAsync(AccountSession session, bool mission, int[] requested, string? fingerprint,
        Func<Account, WeeklyPassClaim, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancel) =>
        {
            var key = fingerprint is null ? null : $"weeklyPass:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancel) is { } saved)
            {
                var receipt = JsonSerializer.Deserialize<Receipt>(saved.ValueJson)!;
                var info = Info(account, now);
                var progress = Progress(account, now);
                if ((long?)info["passEndTime"] != receipt.WindowEnd || mission && ShopService.ResetDay(now) != receipt.Day)
                    return respond(account, new(info, progress, [], 0, [], [], false), now);
                return respond(account, new(info, progress, receipt.Ids, receipt.Points, receipt.Rewards,
                    account.Items.Where(row => receipt.Items.Contains(row.InstanceId)).ToArray(), receipt.Mailed), now);
            }
            if (content.WeeklyAt(now) is not { } window || !Unlocked(account)) return null;
            var state = Read(account, window);
            var awards = new PassAwards(inventory, mailbox);
            var ids = new SortedSet<int>();
            var requestedIds = requested.ToHashSet();
            var points = 0;
            if (mission)
            {
                var day = Day(state, now);
                foreach (var row in Missions(window).Where(row => requestedIds.Contains(row.Id)))
                {
                    if (day[Key(row.Id)] is not JsonObject progress || ((int?)progress["count"] ?? 0) < row.Goal ||
                        (bool?)progress["claimed"] == true) continue;
                    progress["claimed"] = true;
                    points = checked(points + row.PassPoints);
                    ids.Add(row.Id);
                }
                if (ids.Count > 0)
                {
                    SaveDay(state, day, now);
                    state["passPoint"] = checked(((int?)state["passPoint"] ?? 0) + points);
                }
            }
            else
            {
                var current = (int?)state["passPoint"] ?? 0;
                var free = state["normalRewardStep"] as JsonArray ?? new JsonArray();
                var premium = state["addRewardStep"] as JsonArray ?? new JsonArray();
                var bought = content.Goods.SingleOrDefault(row => row.Id == window.PremiumGoods) is { } product &&
                    WarPaidEntitlement.OwnsAbility(account, product.Ability, now);
                foreach (var row in content.WeeklyRewards.Where(row => row.PassId == window.Id && row.Points <= current &&
                    requestedIds.Contains(row.Step)).OrderBy(row => row.Step))
                {
                    if (!free.Any(step => (int?)step == row.Step) && awards.Grant(account, row.Free, now))
                    {
                        free.Add(row.Step);
                        ids.Add(row.Step);
                    }
                    if (bought && !premium.Any(step => (int?)step == row.Step) && awards.Grant(account, row.Premium, now))
                    {
                        premium.Add(row.Step);
                        ids.Add(row.Step);
                    }
                }
                if (free.Parent is null) state["normalRewardStep"] = free;
                if (premium.Parent is null) state["addRewardStep"] = premium;
            }
            if (ids.Count > 0) Save(account, window, state);
            var result = respond(account, new(Info(account, now), Progress(account, now), ids.ToArray(), points,
                awards.Rewards, awards.Items.Values.ToArray(), awards.Mailed), now);
            if (key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = JsonSerializer.Serialize(new Receipt(window.Ends,
                    ShopService.ResetDay(now), ids.ToArray(), points, awards.Rewards.ToArray(), awards.Items.Keys.ToArray(), awards.Mailed)) });
            return result;
        }, token);

    private IEnumerable<WeeklyPassMission> Missions(WeeklyPassWindow window) =>
        content.WeeklyMissions.Where(row => row.PassId == window.Id);

    private bool Unlocked(Account account) => Unlocked(account, content);

    private static bool Unlocked(Account account, PassContent content) =>
        (int?)AccountProgressFragments.Read(account, "accountInfo")?["sLv"] >= content.WeeklyUnlockLevel &&
        StoryClearProgress.HasCleared(StoryClearProgress.Project(account), content.WeeklyUnlockStage);

    private static string Key(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static JsonObject Day(JsonObject state, long now) =>
        state["days"]?[Key(ShopService.ResetDay(now))] as JsonObject ?? new JsonObject();

    private static void SaveDay(JsonObject state, JsonObject day, long now)
    {
        var days = state["days"] as JsonObject ?? new JsonObject();
        if (day.Parent is null) days[Key(ShopService.ResetDay(now))] = day;
        if (days.Parent is null) state["days"] = days;
    }

    private static JsonObject Read(Account account, WeeklyPassWindow window)
    {
        if (AccountProgressFragments.Read(account, Field)?[Key(window.Ends)] is JsonObject local) return local;
        if (AccountProgressFragments.Read(account, "userWeeklyPassInfo") is JsonObject imported &&
            (int?)imported["passID"] == window.Id && (long?)imported["passEndTime"] == window.Ends) return imported;
        return new JsonObject();
    }

    private static void Save(Account account, WeeklyPassWindow window, JsonObject state)
    {
        var windows = AccountProgressFragments.Read(account, Field)?.AsObject() ?? new JsonObject();
        windows[Key(window.Ends)] = state.DeepClone();
        AccountProgressFragments.Save(account, Field, windows);
    }
}
