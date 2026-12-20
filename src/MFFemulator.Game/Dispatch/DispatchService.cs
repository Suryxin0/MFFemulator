using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record DispatchAssignment(int Slot, int HeroGroup);
public sealed record DispatchExperience(long Experience, int Level, int Earned, int BonusRate, WarMissionRewards Awards);
public sealed record DispatchRewardClaim(JsonObject Chapter, WarMissionRewards Awards);

public sealed class DispatchService(IAccountReceiptStore accounts, WarContent content, HigherGrowthContent higher,
    RewardInventory inventory, MailboxService mailbox, Func<int, int>? random = null)
{
    private const string Chapters = "dispatchChapterList";
    private const string Objectives = "dispatchObjectives";
    public const int UpgradeMailSource = 110;
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private static readonly (int Tier, int Grade, int Score)[] Samples =
    [
        (1, 1, 0), (1, 2, 3542), (1, 3, 3750), (1, 4, 8542), (1, 5, 16073), (1, 6, 31073),
        (2, 1, 50000), (2, 3, 54792), (2, 4, 89999), (2, 6, 123198),
        (3, 1, 110656), (3, 6, 218968), (4, 6, 358131),
    ];

    public JsonArray Assignments(Account account) =>
        AccountProgressFragments.Read(account, Chapters)?.AsArray() ?? new JsonArray();

    public JsonArray Scores(Account account)
    {
        var known = AccountProgressFragments.Read(account, "dispatchHeroScores")?.AsArray() ?? new JsonArray();
        var groups = known.OfType<JsonObject>().Select(row => (int)row["heroGroupId"]!).ToHashSet();
        foreach (var hero in account.Characters.Select(row => higher.Heroes.GetValueOrDefault(row.CharacterId))
                     .OfType<HigherHero>().GroupBy(row => row.Group))
        {
            if (!groups.Add(hero.Key)) continue;
            var score = (long)hero.Max(row => EstimateScore(row.Tier, row.Grade));
            known.Add(new JsonObject { ["heroGroupId"] = hero.Key, ["score"] = score });
        }
        return known;
    }

    internal static int EstimateScore(int tier, int grade)
    {
        var points = Samples.Where(row => row.Tier == Math.Clamp(tier, 1, 4)).ToArray();
        var lower = points.LastOrDefault(row => row.Grade <= grade, points[0]);
        var upper = points.FirstOrDefault(row => row.Grade >= grade, points[^1]);
        if (lower.Grade == upper.Grade) return lower.Score;
        return lower.Score + (upper.Score - lower.Score) * (grade - lower.Grade) / (upper.Grade - lower.Grade);
    }

    private long AssignmentScore(Account account, JsonObject? chapter)
    {
        var groups = (chapter?["dispatchHeroList"] as JsonArray)?.OfType<JsonObject>()
            .Select(row => (int)row["heroGroupId"]!).ToHashSet() ?? [];
        return Scores(account).OfType<JsonObject>()
            .Where(row => groups.Contains((int)row["heroGroupId"]!)).Sum(row => (long)row["score"]!);
    }

    internal DispatchExperience? AwardExperience(Account account, WarStage stage, int rank, long now)
    {
        if (stage.Type != 54 ||
            content.Scores.GetValueOrDefault(checked(stage.Id * 10 + Math.Clamp(rank, 1, 3))) is not { Points: > 0 } award)
            return null;
        var assigned = Assignments(account).OfType<JsonObject>().SingleOrDefault(row => (int?)row["no"] == stage.Chapter);
        var score = AssignmentScore(account, assigned);
        var bonus = content.DispatchGrowth.LastOrDefault(threshold => score >= threshold.Score)?.ExperienceRate ?? 0;
        var earned = checked((int)((long)award.Points * (10_000 + bonus) / 10_000));
        var profile = AccountProgressFragments.Read(account, "accountInfo")!.AsObject();
        var experience = checked(((long?)profile["dispatchExp"] ?? 0) + earned);
        var level = Math.Max(1, (int?)profile["dispatchLevel"] ?? 1);
        var pending = AccountProgressFragments.Read(account, "dispatchLevelRewardsPending")?.AsArray();
        while (content.DispatchLevels.TryGetValue(level + 1, out var next) &&
               next.RequiredExperience > 0 && experience >= next.RequiredExperience)
        {
            experience -= next.RequiredExperience;
            level = next.Level;
            if (next.Reward.Quantity > 0)
                (pending ??= new JsonArray()).Add(new JsonObject { ["level"] = level, ["type"] = next.Reward.Type,
                    ["value"] = next.Reward.Value, ["qty"] = next.Reward.Quantity });
        }
        var awards = new List<WarReward>();
        if (pending is not null)
        {
            foreach (var row in pending.OfType<JsonObject>().ToArray())
            {
                if ((int?)row["type"] != 300 || (int?)row["value"] is not int pool || (int?)row["qty"] is not > 0 ||
                    !mailbox.SupportsShopReward(new(300, pool, 1)))
                    continue;
                var count = (int)row["qty"]!;
                for (var copy = 0; copy < count; copy++)
                    mailbox.QueueRandom(account, UpgradeMailSource, now, int.MaxValue, pool);
                awards.Add(new(300, pool, count));
                pending.Remove(row);
            }
            AccountProgressFragments.Save(account, "dispatchLevelRewardsPending", pending);
        }
        profile["dispatchExp"] = experience;
        profile["dispatchLevel"] = level;
        AccountProgressFragments.Save(account, "accountInfo", profile);
        return new(experience, level, earned, bonus, new(awards, []));
    }

    public Task<JsonObject?> ClaimAsync(AccountSession session, int chapter, string? fingerprint,
        Func<Account, DispatchRewardClaim, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : "dispatch:reward:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            var chapters = Assignments(account);
            var assigned = chapters.OfType<JsonObject>().SingleOrDefault(row => (int?)row["no"] == chapter);
            var since = (long?)assigned?["lastRewardTimestamp"] ?? 0;
            if (assigned?["dispatchHeroList"] is not JsonArray { Count: > 0 } ||
                since <= 0 ||
                !content.DispatchMinimum.TryGetValue(chapter, out var minimum) || now - since < minimum) return null;
            var achieved = AccountProgressFragments.Read(account, Objectives)?.AsObject();
            var stars = content.DispatchObjectives.Where(stage => content.Stages[stage.Key].Chapter == chapter)
                .SelectMany(stage => stage).Count(rule =>
                    achieved?.ContainsKey(rule.Id.ToString(CultureInfo.InvariantCulture)) == true);
            var maximum = content.DispatchMaximum[chapter].Where(row => row.Rank <= stars).Max(row => row.Maximum);
            var seconds = Math.Min(now - since, maximum);
            var profile = AccountProgressFragments.Read(account, "accountInfo");
            var score = AssignmentScore(account, assigned);
            var growth = content.DispatchGrowth.LastOrDefault(row => row.Score <= score)?.RewardRate ?? 0;
            var level = content.DispatchLevels.GetValueOrDefault((int?)profile?["dispatchLevel"] ?? 1)?.RewardRate ?? 0;
            var coins = checked((int)(seconds / 60 * 200 * (10_000 + growth + level) / 10_000));
            var rewards = new List<WarReward> { new(3, 0, coins) };
            var vip = (int?)AccountProgressFragments.Read(account, "vip")?["level"] ?? 0;
            var rules = content.DispatchTimedRewards[chapter].Where(row => row.Vip <= vip && row.Seconds <= seconds);
            var eligible = rules.SelectMany(row => row.Pool > 0 ? content.Candidates[row.Pool] : [row.Reward])
                .Where(reward => reward.Type != 3 && inventory.CanGrantFixed(reward.Type, reward.Value)).Distinct()
                .ToLookup(reward => reward.Value == 46 ? 0 : reward.Type == 2 || reward.Value == 2001 ? 1 : 2);
            var categories = content.DispatchCategoryWeights.Where(row => eligible.Contains(row.Category)).ToArray();
            for (var index = 0; index < seconds / 600 && categories.Length > 0; index++)
            {
                var roll = draw(categories.Sum(row => row.Weight));
                var category = categories.First(row => (roll -= row.Weight) < 0).Category;
                var varieties = eligible[category].GroupBy(row => (row.Type, row.Value)).OrderBy(group => group.Key).ToArray();
                var quantities = varieties[draw(varieties.Length)].OrderBy(row => row.Quantity).ToArray();
                var quantityRoll = draw(100);
                var quantityIndex = content.DispatchQuantityWeights.First(row => (quantityRoll -= row.Weight) < 0).Index;
                rewards.Add(quantities[Math.Min(quantities.Length - 1, quantityIndex)]);
            }
            assigned["lastRewardTimestamp"] = now - seconds % 60;
            AccountProgressFragments.Save(account, Chapters, chapters);
            var result = respond(account, new(assigned.DeepClone().AsObject(), Grant(account, rewards)), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, cancellationToken);

    private WarMissionRewards Grant(Account account, IEnumerable<WarReward> rewards)
    {
        var combined = rewards.GroupBy(reward => (reward.Type, reward.Value)).Select(group =>
            new WarReward(group.Key.Type, group.Key.Value, group.Sum(row => row.Quantity))).ToArray();
        var updated = combined.SelectMany(row => inventory.GrantFixed(account, row.Type, row.Value, row.Quantity))
            .DistinctBy(row => row.InstanceId).ToArray();
        return new(combined, updated);
    }

    public Task<JsonObject?> AssignAsync(AccountSession session, int chapter, IReadOnlyList<DispatchAssignment> assignments,
        string? fingerprint, Func<JsonObject, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : "dispatch:assign:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            if (!content.DispatchSlots.ContainsKey((chapter, 1))) return null;
            var clears = StoryClearProgress.Project(account);
            var roster = account.Characters.Select(hero => (int)JsonNode.Parse(hero.DetailsJson)!["gid"]!).ToHashSet();
            if (assignments.Any(x => !roster.Contains(x.HeroGroup) ||
                    !content.DispatchSlots.TryGetValue((chapter, x.Slot), out var slot) ||
                    slot.RequiredStage != 0 && !StoryClearProgress.HasCleared(clears, slot.RequiredStage)) ||
                assignments.Select(x => x.Slot).Distinct().Count() != assignments.Count)
                return null;

            var chapters = Assignments(account);
            var row = chapters.OfType<JsonObject>().SingleOrDefault(x => (int?)x["no"] == chapter);
            if (row is null)
            {
                row = new JsonObject { ["no"] = chapter };
                chapters.Add(row);
            }
            var heroes = new JsonArray(assignments.OrderBy(x => x.Slot).Select(x => (JsonNode)new JsonObject
                { ["slotNo"] = x.Slot, ["heroGroupId"] = x.HeroGroup }).ToArray());
            if (!JsonNode.DeepEquals(row["dispatchHeroList"], heroes))
            {
                row["dispatchHeroList"] = heroes;
                row["lastRewardTimestamp"] = assignments.Count > 0 ? now : 0;
                AccountProgressFragments.Save(account, Chapters, chapters);
            }
            var response = respond(row.DeepClone().AsObject(), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    internal static AccountCharacter[] BattleTeam(Account account)
    {
        var profile = AccountProgressFragments.Read(account, "accountInfo")!;
        var deck = (int?)profile["curDeckNo"] ?? 0;
        if (deck <= 0 || profile["heroID"] is not JsonArray slots || deck > slots.Count / 3)
            return [];
        var ids = slots.Skip((deck - 1) * 3).Take(3).Select(slot => (long?)slot).ToHashSet();
        return account.Characters.Where(hero => ids.Contains(hero.CharacterId)).ToArray();
    }

    internal JsonArray RecordClear(Account account, WarBattleFinish battle, JsonObject started)
    {
        var changed = new JsonArray();
        if (!content.DispatchObjectives.Contains(battle.Stage)) return changed;
        var groups = (started["dispatchTeam"] as JsonArray)?.Select(group => (int)group!).ToHashSet() ?? [];
        var traits = (started["dispatchForms"] as JsonArray)?
            .Select(form => content.DispatchHeroes.GetValueOrDefault((long)form!)).OfType<DispatchHeroTraits>()
            .ToArray() ?? [];
        var saved = AccountProgressFragments.Read(account, Objectives)?.AsObject() ?? new JsonObject();
        foreach (var objective in content.DispatchObjectives[battle.Stage])
        {
            var target = objective.Target;
            var value = objective.Value2;
            var reached = objective.Condition switch
            {
                79 => objective.Value1 == battle.Stage && battle.ClearTime > 0 && battle.ClearTime <= value,
                80 => value == battle.Stage && groups.Contains(objective.Value1),
                198 => battle.SurvivedHeroes >= target,
                199 => battle.RemainingHealthPercent > target,
                200 => traits.Count(hero => hero.Class == value) >= target,
                201 => traits.Count(hero => hero.Gender == value) >= target,
                202 => traits.Count(hero => hero.Camp == value) >= target,
                203 => traits.Count(hero => hero.Species == value) >= target,
                204 => traits.Count(hero => hero.Abilities.Contains(value)) >= target,
                _ => false,
            };
            var id = objective.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!reached || saved.ContainsKey(id)) continue;
            var row = new JsonObject { ["achID"] = objective.Id, ["acc"] = objective.Target, ["state"] = 1 };
            saved.Add(id, row);
            changed.Add(row.DeepClone());
        }
        if (changed.Count > 0) AccountProgressFragments.Save(account, Objectives, saved);
        return changed;
    }

    public void WriteObjectives(Account account, JsonObject achievementList)
    {
        if (AccountProgressFragments.Read(account, Objectives) is not JsonObject saved) return;
        var progress = achievementList["progressList"]!.AsArray();
        var known = progress.OfType<JsonObject>().Select(x => (int?)x["achID"]).ToHashSet();
        foreach (var entry in saved.Select(x => x.Value!).Where(x => !known.Contains((int?)x["achID"])))
            progress.Add(entry.DeepClone());
    }
}
