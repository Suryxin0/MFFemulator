using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record DailyAchievementProgress(int Id, int Count, int State);
public sealed record DailyAchievementClaim(int[] Ids, WarReward[] Rewards, long DayEnd, AchievementClaim? Weekly = null);

public sealed class DailyAchievements(IAccountReceiptStore accounts, DailyAchievementContent content, RewardInventory inventory,
    Achievements? achievements = null)
{
    private const string ProgressField = "dailyAchievements";
    public const int Category = 1;
    private const int InProgress = 0;
    private const int Ready = 1;
    private const int Claimed = 2;

    public IReadOnlySet<int> KnownIds { get; } = content.Definitions.Select(row => row.Id).ToHashSet();
    public static long NextReset(long now) => ShopService.ResetDay(now);

    public static void Apply(Account account, DailyAchievementContent content, long now)
    {
        if (account.DailyAchievementEvents.Count == 0) return;
        var day = Day.Read(account, content, now);
        var changed = false;
        var completed = 0;
        foreach (var definition in day.Definitions)
        {
            var amount = account.DailyAchievementEvents.GetValueOrDefault(definition.Activity);
            if (amount <= 0 || day.IsClaimed(definition.Id)) continue;
            var previous = day.Count(definition);
            var updated = Math.Min(definition.Goal, previous + Math.Min(amount, definition.Goal));
            if (updated == previous) continue;
            day.SetCount(definition.Id, checked((int)updated));
            if (definition.Group > 0 && previous < definition.Goal && updated == definition.Goal) completed++;
            changed = true;
        }
        account.DailyAchievementEvents.Clear();
        if (changed) day.Save(account);
        Achievements.AddDailyCompletions(account, now, completed);
    }

    public DailyAchievementProgress[] Progress(Account account, long now, DailyAchievementActivity? activity = null)
    {
        var day = Day.Read(account, content, now);
        return day.Definitions.Where(row => activity is null || row.Activity == activity ||
            row.Activity == DailyAchievementActivity.DailyTasksCompleted).Select(row => new DailyAchievementProgress(row.Id, day.Count(row),
            day.IsClaimed(row.Id) ? Claimed : day.Count(row) >= row.Goal ? Ready : InProgress)).ToArray();
    }

    public Task<JsonObject?> ClaimAsync(AccountSession session, int[]? requested, string? fingerprint,
        Func<Account, DailyAchievementClaim, long, JsonObject> respond, CancellationToken token,
        bool includeWeekly = false) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancel) =>
        {
            var day = Day.Read(account, content, now);
            var receiptKey = fingerprint is null ? null : $"dailyAchievement:{fingerprint}";
            if (receiptKey is not null && await receipts.FindAsync(receiptKey, cancel) is { } previous)
            {
                var recorded = JsonSerializer.Deserialize<DailyAchievementClaim>(previous.ValueJson)!;
                var weekly = recorded.Weekly is null ? null : Achievements.CurrentPeriod(recorded.Weekly, now);
                return respond(account, recorded.DayEnd == day.End ? recorded with { Weekly = weekly }
                    : new([], [], day.End, weekly), now);
            }

            var selected = requested?.ToHashSet();
            var claimed = new List<int>();
            var rewards = new List<WarReward>();
            foreach (var definition in day.Definitions)
            {
                if (selected is not null && !selected.Contains(definition.Id) || day.IsClaimed(definition.Id) ||
                    day.Count(definition) < definition.Goal)
                    continue;
                if (definition.Rewards.Any(reward => !inventory.CanGrantFixed(reward.Type, reward.Value))) continue;

                day.Claim(definition.Id);
                claimed.Add(definition.Id);
                foreach (var reward in definition.Rewards)
                {
                    inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity);
                    if (reward.Type != ShieldProgression.RewardType) rewards.Add(reward);
                }
            }
            if (claimed.Count > 0) day.Save(account);
            var result = new DailyAchievementClaim(claimed.ToArray(), rewards.ToArray(), day.End,
                includeWeekly ? achievements?.ClaimWeekly(account, now) : null);
            if (receiptKey is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = receiptKey, ValueJson = JsonSerializer.Serialize(result) });
            return respond(account, result, now);
        }, token);

    private sealed class Day(JsonObject stored, long end, DailyAchievementDefinition[] definitions, JsonObject counts, HashSet<int> claimed)
    {
        public long End { get; } = end;
        public DailyAchievementDefinition[] Definitions { get; } = definitions;

        public static Day Read(Account account, DailyAchievementContent content, long now)
        {
            var stored = AccountProgressFragments.Read(account, ProgressField)?.AsObject() ?? new JsonObject();
            var targetDay = ShopService.ResetDay(now);
            var roster = stored["roster"]?.Deserialize<int[]>() ?? ExistingRoster(account, content) ?? content.StarterTasks;
            var active = content.Definitions.Where(row => row.Group != 0).ToDictionary(row => row.Id);
            var definitions = roster.Where(active.ContainsKey).Distinct().Select(id => active[id]).Concat(
                content.Definitions.Where(row => row.Group == 0 && row.Activity == DailyAchievementActivity.DailyTasksCompleted)).ToArray();
            var sameDay = (long?)stored["dayEnd"] == targetDay;
            return new(stored, targetDay, definitions,
                sameDay ? stored["counts"]?.AsObject() ?? new JsonObject() : new JsonObject(),
                sameDay ? stored["claimed"]?.Deserialize<HashSet<int>>() ?? [] : []);
        }

        private static int[]? ExistingRoster(Account account, DailyAchievementContent content)
        {
            if (AccountProgressFragments.Read(account, "achievementList")?["progressList"] is not JsonArray entries) return null;
            var known = content.Definitions.Where(row => row.Group > 0).ToDictionary(row => row.Id);
            var ids = entries.OfType<JsonObject>().Select(row => (int?)row["achID"] ?? 0)
                .Where(known.ContainsKey).Distinct().ToArray();
            return ids.Length != 0 && ids.Select(id => known[id].Group).Distinct().Count() == 1 ? ids : null;
        }

        public bool IsClaimed(int id) => claimed.Contains(id);
        public void Claim(int id) => claimed.Add(id);

        public int Count(DailyAchievementDefinition definition) => definition.Activity == DailyAchievementActivity.DailyTasksCompleted
            ? Math.Min(definition.Goal, Definitions.Count(row => row.Group > 0 && (claimed.Contains(row.Id) || SavedCount(row.Id) >= row.Goal)))
            : SavedCount(definition.Id);

        private int SavedCount(int id) => (int?)counts[id.ToString(CultureInfo.InvariantCulture)] ?? 0;

        public void SetCount(int id, int count) => counts[id.ToString(CultureInfo.InvariantCulture)] = count;

        public void Save(Account account)
        {
            stored["roster"] ??= JsonSerializer.SerializeToNode(Definitions.Where(row => row.Group > 0).Select(row => row.Id));
            stored["dayEnd"] = End;
            if (counts.Parent is null) stored["counts"] = counts;
            stored["claimed"] = JsonSerializer.SerializeToNode(claimed.Order());
            AccountProgressFragments.Save(account, ProgressField, stored);
        }
    }
}
