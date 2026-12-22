using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public enum GuidedAction { Select, Claim, SkillPreview, Tip, AcademyStage }

public sealed record GuidedTaskResult(JsonObject? Growth, JsonArray Progress, JsonArray? Tips,
    int Complete, MailReward[] Rewards, JsonObject[] Items, bool Mailed,
    JsonObject? SelectedHero = null, bool Recruited = false, JsonObject? Agent = null,
    JsonArray? Squad = null, long? Representative = null, JsonObject? Academy = null, JsonArray? NewHeroes = null);

public sealed class GrowthMissionService(IHeroGrowthAccountStore accounts, GuidedTaskContent content,
    HigherGrowthContent heroes, CraftingHeroRewards heroRewards, RewardInventory inventory, MailboxService mailbox)
{
    private const string Growth = AccountGuideService.GrowthMissionField;
    private const string Tips = AccountGuideService.TipRewardField;
    private const string Activity = "guidedMissionActivity";
    private const string Academy = "sagInfo";
    private const int InProgress = 0;
    private const int Ready = 1;
    private const int Claimed = 2;
    public const int SkillPreview = 252;

    private sealed record Receipt(int Complete, MailReward[] Rewards, long[] Items, bool Mailed, int Selected = 0,
        bool Recruited = false, int ClaimedMission = 0, int[]? AcademyHeroes = null);

    public JsonArray Progress(Account account)
    {
        if (Active(account, content) is not { } active) return [];
        return [ProgressRow(active.Step.Id, Count(account, active.Quest, active.Step))];
    }

    public Task<JsonObject?> ExecuteAsync(AccountSession session, GuidedAction action, int id, string? fingerprint,
        Func<Account, GuidedTaskResult, long, JsonObject> project, CancellationToken token) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancellation) =>
        {
            var key = fingerprint is null ? null : $"guidedTask:{action}:{fingerprint}";
            var previous = key is null ? null : await receipts.FindAsync(key, cancellation);
            var agent = (CraftingHeroGrant?)null;
            Receipt? receipt;
            if (previous is not null)
                receipt = JsonSerializer.Deserialize<Receipt>(previous.ValueJson)!;
            else
            {
                receipt = action switch
                {
                    GuidedAction.Select => Select(account, id, now, out agent),
                    GuidedAction.Claim => Claim(account, id, now),
                    GuidedAction.SkillPreview => Preview(account),
                    GuidedAction.Tip => ClaimTip(account, id, now),
                    GuidedAction.AcademyStage => ClaimAcademyStage(account, now),
                    _ => null,
                };
                if (receipt is null) return null;
                if (key is not null)
                    receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = JsonSerializer.Serialize(receipt) });
            }
            var progress = Progress(account);
            var state = AccountProgressFragments.Read(account, Growth)?.AsObject();
            var currentMission = (int?)state?["missionID"] ?? 0;
            var complete = currentMission == 0 || currentMission == receipt.ClaimedMission ? receipt.Complete : 0;
            if (complete > 0)
                progress.Insert(0, new JsonObject
                {
                    ["achID"] = complete,
                    ["acc"] = content.Steps[complete].Goal,
                    ["state"] = Claimed,
                });
            var selected = receipt.Selected != 0 && currentMission == receipt.Selected
                ? FindHero(account, content.Quests[receipt.Selected].HeroGroup) : null;
            var items = account.Items.Where(row => receipt.Items.Contains(row.InstanceId))
                .Select(InventoryChanges.ProjectItem).ToArray();
            var academyHeroes = receipt.AcademyHeroes is null ? null : new JsonArray(receipt.AcademyHeroes
                .Select(group => FindHero(account, group)).OfType<AccountCharacter>()
                .Select(HeroGrowthService.Snapshot).ToArray());
            return project(account, new(state, progress, action == GuidedAction.Tip
                ? AccountProgressFragments.Read(account, Tips)?.AsArray() : null,
                complete, receipt.Rewards, items, receipt.Mailed,
                selected is null ? null : HeroGrowthService.Snapshot(selected), receipt.Recruited,
                agent?.Agent, agent?.SquadProgress, agent?.Representative,
                action == GuidedAction.AcademyStage ? AccountProgressFragments.Read(account, Academy)?.AsObject() : null,
                academyHeroes), now);
        }, token);

    public static void RecordEvents(Account account, GuidedTaskContent content)
    {
        if (account.DailyAchievementEvents.Count == 0 && account.AchievementEvents.Count == 0 ||
            Active(account, content) is not { } active || !EventStage(active.Step)) return;
        var step = active.Step;
        var simple = account.DailyAchievementEvents.GetValueOrDefault((DailyAchievementActivity)step.Activity);
        var scoped = account.AchievementEvents.Where(row => (int)row.Key.Activity == step.Activity &&
            Matches(step.Value1, row.Key.Value1) && Matches(step.Value2, row.Key.Value2)).Sum(row => row.Value);
        Increase(account, active.Quest, step, Math.Max(simple, scoped));
    }

    private static bool Matches(int target, int? value) => target is 0 or 99999 || target == value;

    private Receipt? Select(Account account, int id, long now, out CraftingHeroGrant? grant)
    {
        grant = null;
        if (!content.Quests.TryGetValue(id, out var quest) || quest.Paid) return null;
        var state = AccountProgressFragments.Read(account, Growth)?.AsObject() ?? new JsonObject();
        if ((int?)state["missionID"] is > 0 and var active)
            return active == id ? new(0, [], [], false, active) : null;
        var completed = (state["completeIDList"] as JsonArray)?.Select(row => (int?)row).ToHashSet() ?? [];
        var tierThree = completed.Count(row => row is int done && content.Quests.GetValueOrDefault(done)?.Tier == 3);
        var tierTwo = completed.Count(row => row is int done && content.Quests.GetValueOrDefault(done)?.Tier == 2);
        var tierTwoSinceLastThree = tierTwo - tierThree * content.TierThreeRequired;
        if (completed.Contains(id) || tierThree >= content.TierThreeLimit ||
            quest.Tier == 2 && tierTwoSinceLastThree >= content.TierThreeRequired ||
            quest.Tier == 3 && tierTwoSinceLastThree < content.TierThreeRequired) return null;
        if (!StoryClearProgress.HasCleared(StoryClearProgress.Project(account), content.UnlockStage) &&
            completed is not { Count: > 0 }) return null;
        var previous = FindHero(account, quest.HeroGroup);
        var currentForm = previous is null ? null : heroes.Heroes.GetValueOrDefault(previous.CharacterId);
        if (previous is null || quest.Tier == 3 && currentForm is ({ Tier: < 2 } or { Grade: < 6 }))
        {
            grant = heroRewards.AdvanceTo(account, quest.Hero, now);
            if (grant?.Hero is null) return null;
            if (previous is null) DailyAchievementEvents.Record(account, DailyAchievementActivity.HeroRecruited);
        }
        state["completeIDList"] ??= new JsonArray();
        state["purchaseMap"] ??= new JsonObject();
        state["experienceUniformGoodsMap"] ??= new JsonObject();
        state["popUpCount"] = Math.Max(1, (int?)state["popUpCount"] ?? 0);
        state["missionID"] = quest.Id;
        state["heroGroupID"] = quest.HeroGroup;
        var first = content.Following[(quest.Group, 0)];
        state["achievementID"] = first.Id;
        AccountProgressFragments.Save(account, Growth, state);
        SaveCount(account, ActivityState(account), quest.Id, first.Id, 0);
        return new(0, [], [], false, id, previous is null);
    }

    private Receipt? Claim(Account account, int id, long now)
    {
        if (Active(account, content) is not { } active || active.Step.Id != id ||
            Count(account, active.Quest, active.Step).State != Ready)
            return new(0, [], [], false);
        var items = active.Step.Rewards.Select(row => Resolve(active.Quest, row)).ToArray();
        if (Deliver(account, items, now, active.Step.Id) is not { } receipt) return null;
        if (content.Following.TryGetValue((active.Quest.Group, id), out var next))
            active.State["achievementID"] = next.Id;
        else
        {
            var completed = active.State["completeIDList"] as JsonArray ?? [];
            if (!completed.Any(row => (int?)row == active.Quest.Id)) completed.Add(active.Quest.Id);
            if (completed.Parent is null) active.State["completeIDList"] = completed;
            active.State["achievementID"] = 0;
            active.State["missionID"] = 0;
            active.State["heroGroupID"] = 0;
        }
        AccountProgressFragments.Save(account, Growth, active.State);
        SaveCount(account, ActivityState(account), (int)active.State["missionID"]!, (int)active.State["achievementID"]!, 0);
        return receipt with { ClaimedMission = active.Quest.Id };
    }

    private Receipt? ClaimTip(Account account, int pageId, long now)
    {
        if (!content.Pages.TryGetValue(pageId, out var page)) return null;
        var list = AccountProgressFragments.Read(account, Tips)?.AsArray() ?? [];
        if (list.Any(row => (int?)row == pageId) ||
            page.Stage > 0 && !StoryClearProgress.HasCleared(StoryClearProgress.Project(account), page.Stage))
            return new(0, [], [], false);
        if (Deliver(account, [page.Reward], now) is not { } receipt) return null;
        list.Add(pageId);
        AccountProgressFragments.Save(account, Tips, list);
        return receipt;
    }

    private Receipt? ClaimAcademyStage(Account account, long now)
    {
        if (AccountProgressFragments.Read(account, Academy) is not JsonObject state ||
            (int?)state["nextRewardMissioID"] is not { } next || (int?)state["accScore"] is not { } score)
            return null;
        var rewards = new List<MailReward>();
        var grantedHeroes = new HashSet<int>();
        while (content.AcademyStages.TryGetValue(next, out var stage) && score >= stage.Score)
        {
            var copies = stage.Next == next ? score / stage.Score : 1;
            var reward = stage.Reward with { Quantity = checked(stage.Reward.Quantity * copies) };
            if (reward.Type == 200)
            {
                // The owned-at-target compensation has no confirmed rule for this reward.
                var group = heroes.Heroes.GetValueOrDefault(reward.Value)?.Group;
                var prior = group is int id ? FindHero(account, id) : null;
                if (heroRewards.AdvanceTo(account, reward.Value, now)?.Hero is not JsonObject hero) return null;
                if (prior is null) DailyAchievementEvents.Record(account, DailyAchievementActivity.HeroRecruited);
                grantedHeroes.Add((int)hero["gid"]!);
            }
            rewards.Add(reward);
            score -= copies * stage.Score;
            next = stage.Next;
        }
        if (rewards.Count == 0) return new(0, [], [], false);
        if (Deliver(account, rewards.Where(row => row.Type != 200).ToArray(), now, achievement: true) is not { } delivered)
            return null;
        state["accScore"] = score;
        state["nextRewardMissioID"] = next;
        AccountProgressFragments.Save(account, Academy, state);
        return delivered with { Rewards = rewards.ToArray(), AcademyHeroes = grantedHeroes.ToArray() };
    }

    private Receipt Preview(Account account)
    {
        if (Active(account, content) is { Step.Activity: SkillPreview } active)
            Increase(account, active.Quest, active.Step, 1);
        return new(0, [], [], false);
    }

    private Receipt? Deliver(Account account, MailReward[] rewards, long now, int complete = 0, bool achievement = false)
    {
        if (rewards.Any(row => IsMail(row) ? !mailbox.SupportsShopReward(row) :
            !inventory.CanGrantFixed(row.Type, row.Value))) return null;
        var items = new List<long>();
        foreach (var row in rewards)
            if (IsMail(row))
            {
                if (complete > 0 || achievement) mailbox.QueueAchievementReward(account, now, row);
                else mailbox.QueueGift(account, now, row);
            }
            else
                items.AddRange(inventory.GrantFixed(account, row.Type, row.Value, row.Quantity).Select(item => item.InstanceId));
        return new(complete, rewards, items.Distinct().ToArray(), rewards.Any(IsMail));
    }

    private static bool IsMail(MailReward row) => row.Type is 300 or 307;

    private static MailReward Resolve(GuidedQuest quest, MailReward row) => row switch
    {
        { Type: 101, Value: 0 } => row with { Type = 100, Value = quest.Biometric },
        { Type: 102, Value: 0 } => row with { Type = 100, Value = quest.MasteryMaterial },
        { Type: 104, Value: 0 } => row with { Type = 100, Value = quest.TierMaterial },
        _ => row,
    };

    private (int Count, int State) Count(Account account, GuidedQuest quest, GuidedObjective step)
    {
        var state = ActivityState(account);
        if ((int?)HistoricalStep(account, state, step.Id)?["state"] == Claimed) return (step.Goal, Claimed);
        var hero = FindHero(account, quest.HeroGroup);
        var form = hero is null ? null : heroes.Heroes.GetValueOrDefault(hero.CharacterId);
        var details = hero is null ? null : JsonNode.Parse(hero.DetailsJson);
        var reached = step.Activity switch
        {
            206 => form?.Grade >= step.Value1,
            207 => (int?)details?["aLv"] >= step.Value1,
            208 => hero?.Level >= step.Value1,
            209 => form?.Tier >= step.Value1,
            210 => HasEquipment(details, step.Value1),
            211 => (int?)details?["pg"] >= step.Value1,
            _ => false,
        };
        if (reached) return (step.Goal, Ready);
        // An exact stage requirement uses the existing authoritative clear ledger.
        if (step.Activity == 21 &&
            StoryClearProgress.HasCleared(StoryClearProgress.Project(account), step.Value1))
            return (step.Goal, Ready);
        var count = ReadCount(account, state, quest, step);
        return (count, count >= step.Goal ? Ready : InProgress);
    }

    private static bool HasEquipment(JsonNode? hero, int rank) =>
        hero?["equipments"] is JsonArray equipment &&
        equipment.OfType<JsonObject>().Count(row => (int?)row["type"] is >= 1 and <= 4 &&
            (int?)row["id"] % 100 >= rank) == 4;

    private static bool EventStage(GuidedObjective step) =>
        step.Activity is 3 or 9 or 12 or 41 or 43 or 46 or 53 or 68 or 121 or 122 or 154 or 165 or 166 or 205 or 268 ||
        step is { Activity: 1, Value1: 54 };

    private static void Increase(Account account, GuidedQuest quest, GuidedObjective step, long quantity)
    {
        if (quantity <= 0) return;
        var state = ActivityState(account);
        if ((int?)HistoricalStep(account, state, step.Id)?["state"] == Claimed) return;
        var count = ReadCount(account, state, quest, step);
        var next = Math.Min(step.Goal, count + Math.Min(quantity, step.Goal));
        if (next == count) return;
        SaveCount(account, state, quest.Id, step.Id, (int)next);
    }

    private static void SaveCount(Account account, JsonObject state, int quest, int step, int count)
    {
        state["missionID"] = quest;
        state["achievementID"] = step;
        state["count"] = count;
        AccountProgressFragments.Save(account, Activity, state);
    }

    private static JsonObject ActivityState(Account account) =>
        AccountProgressFragments.Read(account, Activity)?.AsObject() ?? new JsonObject();

    private static int ReadCount(Account account, JsonObject state, GuidedQuest quest, GuidedObjective step)
    {
        var count = (int?)state["missionID"] == quest.Id && (int?)state["achievementID"] == step.Id
            ? (int?)state["count"] : (int?)HistoricalStep(account, state, step.Id)?["acc"];
        return Math.Clamp(count ?? 0, 0, step.Goal);
    }

    private static JsonObject? HistoricalStep(Account account, JsonObject state, int step)
    {
        if (state.ContainsKey("missionID")) return null;
        var history = AccountProgressFragments.Read(account, "achievementList")?["progressList"] as JsonArray;
        return history?.OfType<JsonObject>().FirstOrDefault(row => (int?)row["achID"] == step);
    }

    private static (JsonObject State, GuidedQuest Quest, GuidedObjective Step)? Active(Account account, GuidedTaskContent content)
    {
        var state = AccountProgressFragments.Read(account, Growth)?.AsObject();
        return (int?)state?["missionID"] is { } id && content.Quests.TryGetValue(id, out var quest) &&
            (int?)state["achievementID"] is { } stepId && content.Steps.TryGetValue(stepId, out var step) &&
            step.Group == quest.Group ? (state, quest, step) : null;
    }

    private static AccountCharacter? FindHero(Account account, int group) =>
        account.Characters.SingleOrDefault(row => (int?)JsonNode.Parse(row.DetailsJson)?["gid"] == group);

    private static JsonObject ProgressRow(int id, (int Count, int State) progress) =>
        new() { ["achID"] = id, ["acc"] = progress.Count, ["state"] = progress.State };
}
