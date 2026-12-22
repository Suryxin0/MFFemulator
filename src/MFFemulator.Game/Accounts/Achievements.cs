using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record AchievementClaim(int[] Ids, WarReward[] Rewards, long[] ItemSerials, bool SentMail, long? WeekEnd)
{
    internal static AchievementClaim Empty { get; } = new([], [], [], false, null);
}

public sealed class Achievements(IAccountReceiptStore accounts, AchievementContent content, HigherGrowthContent heroes,
    RewardInventory inventory, MailboxService mailbox)
{
    public const int WeeklyCategory = 2;
    private const string ProgressField = "achievementList";
    private const string WeeklyField = "weeklyAchievementProgress";
    private const string ProfileField = "accountInfo";
    private const string PointField = "achievementPoint";
    private const string LevelField = "achievementLv";
    private const string RewardedField = "achievementRewardedLv";

    public bool Knows(int id) => content.Definitions.ContainsKey(id);
    public bool IsWeekly(int id) => content.Definitions.GetValueOrDefault(id)?.Category == WeeklyCategory;

    public static void ApplyEvents(Account account, AchievementContent content)
    {
        if (account.DailyAchievementEvents.Count == 0 && account.AchievementEvents.Count == 0) return;
        var state = Progress.Read(account);
        var changed = false;
        foreach (var (activity, quantity) in account.DailyAchievementEvents)
            Accumulate((int)activity, null, null, quantity);
        foreach (var (activity, quantity) in account.AchievementEvents)
            Accumulate((int)activity.Activity, activity.Value1, activity.Value2, quantity);
        if (changed) state.Save(account);

        void Accumulate(int activity, int? value1, int? value2, long quantity)
        {
            foreach (var row in content.ByActivity[activity])
            {
                if (!Matches(row.Value1, value1, activity == (int)AchievementActivity.AllianceBattle) ||
                    !Matches(row.Value2, value2) || state.Claimed(row.Id)) continue;
                var previous = state.Count(row);
                if (previous >= row.Goal) continue;
                var progress = activity == (int)AchievementActivity.TimelineWinStreak
                    ? Math.Max(previous, quantity) : previous + Math.Min(quantity, row.Goal);
                var count = (int)Math.Min(row.Goal, progress);
                if (count == previous) continue;
                state.Set(row, count, count == row.Goal && IsUnlocked(row, state) ? 1 : 0);
                changed = true;
            }
        }
    }

    private static bool Matches(int need, int? value, bool zeroIsValue = false) =>
        need == 99999 || !zeroIsValue && need == 0 || need == value;

    internal static void AddDailyCompletions(Account account, long now, int completed)
    {
        if (completed == 0) return;
        var week = Week.Read(account, now);
        week.Count = checked(week.Count + completed);
        week.Save(account);
    }

    public void Project(Account account, long now, JsonArray entries)
    {
        var state = Progress.Read(account);
        var facts = new Roster(account, heroes);
        for (var i = entries.Count - 1; i >= 0; i--)
            if (entries[i] is JsonObject entry && (int?)entry["achID"] is { } id && Knows(id)) entries.RemoveAt(i);
        foreach (var definition in content.Ordinary)
        {
            var count = Count(definition, state, facts);
            if (count > 0 || state.Claimed(definition.Id))
                entries.Add(ProjectRow(definition, count, state.Claimed(definition.Id), IsUnlocked(definition, state),
                    state.Entry(definition.Id)));
        }
        ProjectWeekly(account, now, entries);
    }

    public void ProjectWeekly(Account account, long now, JsonArray entries)
    {
        var week = Week.Read(account, now);
        foreach (var row in content.Weekly)
            entries.Add(ProjectRow(row, Math.Min(row.Goal, week.Count), week.Claimed(row.Id), true, null));
    }

    public Task<JsonObject?> ClaimAsync(AccountSession session, IReadOnlyCollection<int> ids, int? category, string? fingerprint,
        Func<Account, AchievementClaim, long, JsonObject> response, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : "achievement:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } old)
                return response(account, CurrentPeriod(JsonSerializer.Deserialize<AchievementClaim>(old.ValueJson)!, now), now);
            var selected = ids.Distinct().Select(id => content.Definitions.GetValueOrDefault(id)).OfType<AchievementDefinition>()
                .Where(row => category is null || row.Category == category).OrderBy(row => row.Id).ToArray();
            var claim = Grant(account, selected, now);
            if (key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = JsonSerializer.Serialize(claim) });
            return response(account, claim, now);
        }, cancellationToken);

    internal AchievementClaim ClaimWeekly(Account account, long now) => Grant(account, content.Weekly, now);

    internal static AchievementClaim CurrentPeriod(AchievementClaim claim, long now) =>
        claim.WeekEnd is { } end && end != GameCalendar.NextWeeklyReset(now) ? AchievementClaim.Empty : claim;

    private AchievementClaim Grant(Account account, AchievementDefinition[] rows, long now)
    {
        if (rows.Length == 0) return AchievementClaim.Empty;
        var state = Progress.Read(account);
        var week = Week.Read(account, now);
        var facts = new Roster(account, heroes);
        var claimed = new List<int>();
        var rewards = new List<WarReward>();
        var items = new HashSet<long>();
        var mail = false;
        var changedState = false;
        var changedWeek = false;
        var points = 0;
        foreach (var row in rows)
        {
            var weekly = row.Category == WeeklyCategory;
            if (weekly ? week.Claimed(row.Id) || week.Count < row.Goal
                : state.Claimed(row.Id) || Count(row, state, facts) < row.Goal) continue;
            if (!weekly && !IsUnlocked(row, state)) continue;
            if (row.Rewards.Any(reward => !CanGrant(reward))) continue;
            if (weekly)
            {
                week.Claim(row.Id);
                changedWeek = true;
            }
            else
            {
                state.Claim(row);
                changedState = true;
            }
            claimed.Add(row.Id);
            foreach (var reward in row.Rewards)
            {
                if (reward.Type == 1000) continue;
                if (reward.Type is 300 or 307)
                {
                    mailbox.QueueAchievementReward(account, now, Mail(reward));
                    mail = true;
                }
                else
                    foreach (var item in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
                        items.Add(item.InstanceId);
                if (reward.Type != ShieldProgression.RewardType) rewards.Add(reward);
            }
            points = checked(points + row.Points);
        }
        if (changedState) state.Save(account);
        if (changedWeek) week.Save(account);
        if (points > 0) AddPoints(account, points);
        return new(claimed.ToArray(), rewards.ToArray(), items.ToArray(), mail, changedWeek ? week.End : null);
    }

    public Task<JsonObject?> ClaimLevelsAsync(AccountSession session, string? fingerprint,
        Func<Account, AchievementClaim, long, JsonObject> response, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : "achievement-level:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return response(account, JsonSerializer.Deserialize<AchievementClaim>(previous.ValueJson)!, now);
            var profile = AccountProgressFragments.Read(account, ProfileField)?.AsObject();
            if ((int?)profile?[LevelField] is not { } level || (int?)profile[RewardedField] is not { } rewarded)
                return null;
            var granted = new List<WarReward>();
            foreach (var tier in content.Levels.Where(row => row.Level > rewarded && row.Level <= level))
            {
                if (tier.Reward is { } reward)
                {
                    if (!mailbox.SupportsShopReward(Mail(reward))) break;
                    mailbox.QueueAchievementReward(account, now, Mail(reward));
                    granted.Add(reward);
                }
                profile[RewardedField] = tier.Level;
            }
            if ((int?)profile[RewardedField] != rewarded)
                AccountProgressFragments.Save(account, ProfileField, profile);
            var claim = new AchievementClaim([], granted.ToArray(), [], granted.Count > 0, null);
            if (key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = JsonSerializer.Serialize(claim) });
            return response(account, claim, now);
        }, cancellationToken);

    private void AddPoints(Account account, int amount)
    {
        var profile = AccountProgressFragments.Read(account, ProfileField)!.AsObject();
        var points = checked(((int?)profile[PointField] ?? 0) + amount);
        profile[PointField] = points;
        var computed = content.Levels.Last(row => row.Points <= points).Level;
        profile[LevelField] = Math.Max((int?)profile[LevelField] ?? 0, computed);
        AccountProgressFragments.Save(account, ProfileField, profile);
    }

    private bool CanGrant(WarReward reward) => reward.Type switch
    {
        1000 => true,
        300 or 307 => mailbox.SupportsShopReward(Mail(reward)),
        _ => inventory.CanGrantFixed(reward.Type, reward.Value),
    };

    private static MailReward Mail(WarReward reward) => new(reward.Type, reward.Value, reward.Quantity);

    private static int Count(AchievementDefinition row, Progress state, Roster facts) =>
        Math.Min(row.Goal, Math.Max(state.Count(row), facts.Count(row)));

    private static bool IsUnlocked(AchievementDefinition row, Progress state) =>
        row.Prerequisite == 0 || state.Claimed(row.Prerequisite) || (int?)state.Entry(row.Id)?["state"] == 1;

    private static JsonObject ProjectRow(AchievementDefinition row, int count, bool claimed, bool unlocked, JsonObject? saved)
    {
        var output = saved?.DeepClone().AsObject() ?? new JsonObject();
        output["achID"] = row.Id;
        output["acc"] = count;
        output["state"] = claimed ? 2 : count >= row.Goal && unlocked ? 1 : 0;
        return output;
    }

    private sealed class Roster
    {
        private readonly Dictionary<int, (HigherHero Form, AccountCharacter Character, JsonNode Data)> byGroup;
        private readonly int shieldLevel;

        public Roster(Account account, HigherGrowthContent heroes)
        {
            shieldLevel = (int?)AccountProgressFragments.Read(account, ProfileField)?["sLv"] ?? 0;
            byGroup = [];
            foreach (var character in account.Characters)
            {
                if (!heroes.Heroes.TryGetValue(character.CharacterId, out var form)) continue;
                if (JsonNode.Parse(character.DetailsJson) is { } data)
                    byGroup.TryAdd(form.Group, (form, character, data));
            }
        }

        public int Count(AchievementDefinition row)
        {
            if (row.Activity == 10) return shieldLevel >= row.Value1 ? 1 : 0;
            if (row.Activity == 23 && row.Value1 is >= 1 and <= 6)
                return byGroup.Values.Count(hero => hero.Form.Grade >= row.Value1);
            if (row.Category != 3 || !byGroup.TryGetValue(row.Value1, out var hero)) return 0;
            return row.Activity switch
            {
                11 when hero.Character.Level >= row.Value2 => 1,
                47 when hero.Form.Tier >= row.Value2 => 1,
                188 when hero.Data["skill"] is JsonArray { Count: > 8 } skills && (int?)skills[8] is > 0 => 1,
                _ => 0,
            };
        }
    }

    private sealed class Progress(JsonObject data, JsonArray entries, Dictionary<int, JsonObject> indexed, HashSet<int> claimed)
    {
        internal static Progress Read(Account account)
        {
            var data = AccountProgressFragments.Read(account, ProgressField)?.AsObject() ?? new JsonObject();
            var entries = data["progressList"] as JsonArray ?? new JsonArray();
            var indexed = new Dictionary<int, JsonObject>();
            var claimed = new HashSet<int>();
            foreach (var row in entries.OfType<JsonObject>())
                if ((int?)row["achID"] is { } id)
                {
                    indexed.TryAdd(id, row);
                    if ((int?)row["state"] == 2) claimed.Add(id);
                }
            foreach (var field in new[] { "completeList", "completeNotUsingList" })
                if (data[field] is JsonArray completed)
                    foreach (var id in completed)
                        if (id is JsonValue value && value.TryGetValue<int>(out var key)) claimed.Add(key);
            return new(data, entries, indexed, claimed);
        }

        internal JsonObject? Entry(int id) => indexed.GetValueOrDefault(id);
        internal bool Claimed(int id) => claimed.Contains(id);
        internal int Count(AchievementDefinition row) =>
            Claimed(row.Id) || (int?)Entry(row.Id)?["state"] == 1 ? row.Goal : (int?)Entry(row.Id)?["acc"] ?? 0;

        internal void Set(AchievementDefinition row, int count, int state)
        {
            if (!indexed.TryGetValue(row.Id, out var stored))
            {
                stored = new JsonObject { ["achID"] = row.Id };
                indexed.Add(row.Id, stored);
                entries.Add(stored);
            }
            stored["acc"] = count;
            stored["state"] = state;
        }

        internal void Claim(AchievementDefinition row)
        {
            claimed.Add(row.Id);
            Set(row, row.Goal, 2);
        }

        internal void Save(Account account)
        {
            if (entries.Parent is null) data["progressList"] = entries;
            AccountProgressFragments.Save(account, ProgressField, data);
        }
    }

    private sealed class Week(JsonObject ledger, JsonObject state, long end)
    {
        internal long End { get; } = end;
        internal int Count { get => (int?)state["count"] ?? 0; set => state["count"] = value; }
        internal bool Claimed(int id) => state["claimed"] is JsonArray ids && ids.Any(value => (int?)value == id);

        internal void Claim(int id)
        {
            if (state["claimed"] is not JsonArray ids) state["claimed"] = ids = new JsonArray();
            ids.Add(id);
        }

        internal static Week Read(Account account, long now)
        {
            var data = AccountProgressFragments.Read(account, WeeklyField)?.AsObject() ?? new JsonObject();
            var end = GameCalendar.NextWeeklyReset(now);
            return new(data, data[end.ToString(CultureInfo.InvariantCulture)]?.AsObject() ?? new JsonObject(), end);
        }

        internal void Save(Account account)
        {
            if (state.Parent is null) ledger[End.ToString(CultureInfo.InvariantCulture)] = state;
            AccountProgressFragments.Save(account, WeeklyField, ledger);
        }

    }
}
