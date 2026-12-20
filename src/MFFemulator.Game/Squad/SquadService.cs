using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public abstract record SquadAction(int Group);
public sealed record ClaimSquadAchievement(int Achievement) : SquadAction(0);
public sealed record ChangeSquadOption(int Squad, int Achievement, int Skill) : SquadAction(Squad);
public sealed record LevelSquadOption(int Squad, int Achievement, int Skill, int Slot, int Level) : SquadAction(Squad);
public sealed record UpgradeSquadSpecial(int Squad, long Token, bool Common) : SquadAction(Squad);
public sealed record SquadResult(JsonObject Squad, AccountItem? ConsumedToken = null,
    IReadOnlyList<AccountItem>? GrantedItems = null, int RewardItem = 0, int RewardQuantity = 0,
    int? NewLevel = null, int? NewSkill = null);

public sealed class SquadService(IHeroGrowthAccountStore accounts, SquadContent content, HigherGrowthContent heroes,
    UniformContent uniforms, ItemIndexContent inventory, Func<int, int>? random = null)
{
    public const string Field = "squadCollectionInfo";
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private readonly Dictionary<int, ItemDefinition> tokenItems = inventory.Items
        .Where(x => content.Groups.Values.Any(g => g.Token == x.ItemId)).ToDictionary(x => x.ItemId);
    private readonly Dictionary<int, int> uniformGroups = uniforms.Upgrades.Values
        .Where(x => x.Grade == 1).ToDictionary(x => x.Group, x => x.HeroGroup);
    private readonly Dictionary<int, UniformRule> uniformsByItem = uniforms.Upgrades.Values.ToDictionary(x => x.Item);

    public JsonArray Project(Account account, long now)
    {
        var state = ReadState(account);
        var ownership = ReadOwnership(account, now);
        foreach (var row in state.OfType<JsonObject>())
            if (content.Groups.TryGetValue((int?)row["squadID"] ?? 0, out var group))
                UpdateCurrentAchievement(row, group, ownership);
        return state;
    }

    public JsonArray? Changes(Account account, long now, JsonArray? before)
    {
        if (before is null) return null;
        var after = Project(account, now);
        var changed = new JsonArray(after.Where((row, i) => !JsonNode.DeepEquals(row, before[i]))
            .Select(row => row?.DeepClone()).ToArray());
        return changed.Count == 0 ? null : changed;
    }

    public Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint, SquadAction action,
        Func<Account, SquadResult, long, JsonObject> project, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, ct) =>
        {
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            var key = $"squad:{operation}:{digest}";
            if (await receipts.FindAsync(key, ct) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var groupId = action is ClaimSquadAchievement claim
                ? content.Groups.FirstOrDefault(x => x.Value.Achievements.Any(a => a.AchievementId == claim.Achievement)).Key
                : action.Group;
            if (!content.Groups.TryGetValue(groupId, out var group)) return null;
            var rows = ReadState(account);
            var row = rows.OfType<JsonObject>().SingleOrDefault(x => (int?)x["squadID"] == groupId);
            if (row is null) return null;
            var ownership = ReadOwnership(account, now);
            UpdateCurrentAchievement(row, group, ownership);
            var outcome = action switch
            {
                ClaimSquadAchievement request => Claim(account, row, group, request.Achievement),
                ChangeSquadOption request => ChangeOption(account, row, request),
                LevelSquadOption request => LevelOption(account, row, group, request),
                UpgradeSquadSpecial request => Upgrade(account, row, group, request),
                _ => null,
            };
            if (outcome is null) return null;
            if (action is ClaimSquadAchievement) UpdateCurrentAchievement(row, group, ownership);
            AccountProgressFragments.Save(account, Field, rows);
            var response = project(account, outcome, now);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    private JsonArray ReadState(Account account) =>
        AccountProgressFragments.Read(account, Field) as JsonArray ??
        new JsonArray(content.Groups.Keys.Order().Select(id => (JsonNode?)new JsonObject
        {
            ["squadID"] = id, ["squadLv"] = 0, ["squadSpecialOption"] = 0,
            ["squadAchieveLv"] = 0, ["squadAchievement"] = new JsonArray(),
        }).ToArray());

    private Ownership ReadOwnership(Account account, long now)
    {
        var tiers = account.Characters.Select(x => heroes.Heroes.GetValueOrDefault(x.CharacterId))
            .OfType<HigherHero>().GroupBy(x => x.Group).ToDictionary(x => x.Key, x => x.Max(h => h.Tier));
        var costumes = (AccountProgressFragments.Read(account, "costumeInfo") as JsonArray ?? [])
            .OfType<JsonObject>().Where(x => UniformService.IsPermanentOwned(x, now))
            .Select(x => uniformsByItem.GetValueOrDefault((int?)x["cosID"] ?? 0))
            .OfType<UniformRule>().GroupBy(x => x.Group)
            .Select(x => new OwnedCostume(x.Key, x.Max(c => c.Grade))).ToArray();
        return new(tiers, costumes);
    }

    private void UpdateCurrentAchievement(JsonObject row, SquadGroup group, Ownership ownership)
    {
        var level = (int?)row["squadAchieveLv"] ?? 0;
        if (row["squadAchievement"] is not JsonArray achievements ||
            group.Achievements.SingleOrDefault(x => x.Level == level + 1) is not { } rule) return;
        var progress = FindAchievement(row, rule.AchievementId);
        if (progress is null)
        {
            progress = new JsonObject { ["achieveID"] = rule.AchievementId, ["equipOption"] = 0, ["optionList"] = new JsonArray() };
            achievements.Add(progress);
        }
        if ((int?)progress["state"] == 2) return;
        var completed = rule.ConditionType switch
        {
            101 or 201 => rule.Members.Where(g => ownership.Tiers.GetValueOrDefault(g) >= rule.Threshold),
            102 => ownership.Costumes.Where(c => c.Grade >= rule.Threshold && rule.Members.Contains(uniformGroups[c.Group])).Select(c => c.Group),
            202 => ownership.Costumes.Where(c => c.Grade >= rule.Threshold && rule.Members.Contains(c.Group)).Select(c => c.Group),
            _ => throw new InvalidDataException("Unrecognized squad achievement condition."),
        };
        var list = completed.Order().ToArray();
        progress["completeList"] = new JsonArray(list.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        progress["state"] = list.Length >= rule.RequiredCount ? 1 : 0;
    }

    private SquadResult? Claim(Account account, JsonObject row, SquadGroup group, int achievement)
    {
        var rule = group.Achievements.Single(x => x.AchievementId == achievement);
        var progress = FindAchievement(row, achievement);
        if (progress is null || (int?)progress["state"] != 1 ||
            rule.Level != ((int?)row["squadAchieveLv"] ?? 0) + 1) return null;
        var choices = rule.Options.OrderBy(x => x.Key).Select(x => x.Value[0].SkillId).ToArray();
        progress["state"] = 2;
        progress["optionList"] = new JsonArray(choices.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        progress["equipOption"] = choices[0];
        row["squadAchieveLv"] = rule.Level;
        return Reward(account, row, group.Token, rule.Tokens);
    }

    private SquadResult? ChangeOption(Account account, JsonObject row, ChangeSquadOption request)
    {
        var progress = FindAchievement(row, request.Achievement);
        if (progress is null || (int?)progress["state"] != 2 ||
            progress["optionList"] is not JsonArray options || !options.Any(x => (int?)x == request.Skill) ||
            !CurrencyChanges.TrySpendCrystals(account, content.ChangeCrystals)) return null;
        progress["equipOption"] = request.Skill;
        return new(row);
    }

    private SquadResult? LevelOption(Account account, JsonObject row, SquadGroup group, LevelSquadOption request)
    {
        var progress = FindAchievement(row, request.Achievement);
        var rule = group.Achievements.SingleOrDefault(x => x.AchievementId == request.Achievement);
        if (progress is null || (int?)progress["state"] != 2 || progress["optionList"] is not JsonArray options ||
            rule is null || !rule.Options.TryGetValue(request.Slot, out var ladder) ||
            !ladder.Any(x => x.SkillId == request.Skill)) return null;
        var current = ladder.SingleOrDefault(s => options.Any(x => (int?)x == s.SkillId));
        var target = ladder.SingleOrDefault(x => x.SquadOptionLevel == request.Level);
        if (current is null || target is null || current.SquadOptionLevel >= target.SquadOptionLevel) return null;
        var levels = ladder.Where(x => current.SquadOptionLevel < x.SquadOptionLevel && x.SquadOptionLevel <= target.SquadOptionLevel);
        CurrencyChanges.Spend(account, "gcoin", levels.Sum(x => (long)x.LvupPrice));
        var option = options.First(x => (int?)x == current.SkillId)!;
        options[options.IndexOf(option)] = target.SkillId;
        if ((int?)progress["equipOption"] == current.SkillId) progress["equipOption"] = target.SkillId;
        return Reward(account, row, group.Token, levels.Sum(x => x.LvupRewardQty));
    }

    private SquadResult? Upgrade(Account account, JsonObject row, SquadGroup group, UpgradeSquadSpecial request)
    {
        var level = ((int?)row["squadLv"] ?? 0) + 1;
        if (!group.Special.TryGetValue(level, out var rule)) return null;
        var itemId = request.Common ? content.CommonToken : group.Token;
        var token = account.Items.SingleOrDefault(x => x.InstanceId == request.Token && x.ItemId == itemId);
        if (token is null || token.Quantity < rule.LvupPrice) return null;
        InventoryChanges.Consume(account, token, rule.LvupPrice);
        if (draw(10_000) >= rule.SuccessProb) return new(row, ConsumedToken: token);
        row["squadLv"] = level;
        row["squadSpecialOption"] = rule.SkillId;
        return new(row, ConsumedToken: token, NewLevel: level, NewSkill: rule.SkillId);
    }

    private SquadResult Reward(Account account, JsonObject row, int item, int quantity)
    {
        var definition = tokenItems[item];
        return new(row, GrantedItems: InventoryChanges.Add(account, item, definition.ItemType, definition.MaxStack, quantity),
            RewardItem: item, RewardQuantity: quantity);
    }

    private static JsonObject? FindAchievement(JsonObject row, int achievement) =>
        (row["squadAchievement"] as JsonArray)?.OfType<JsonObject>().SingleOrDefault(x => (int?)x["achieveID"] == achievement);

    private sealed record OwnedCostume(int Group, int Grade);
    private sealed record Ownership(IReadOnlyDictionary<int, int> Tiers, IReadOnlyList<OwnedCostume> Costumes);
}
