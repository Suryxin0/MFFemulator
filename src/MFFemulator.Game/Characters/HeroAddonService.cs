using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public enum HeroAddonPoints { Stat, Skill }

public abstract record HeroAddonAction(int Group);
public sealed record OpenHeroAddon(int Group) : HeroAddonAction(Group);
public sealed record EnchantHeroAddon(int Group, int TargetLevel) : HeroAddonAction(Group);
public sealed record RankUpHeroAddon(int Group, bool Automatic) : HeroAddonAction(Group);
public sealed record SelectHeroAddonPoints(int Group, HeroAddonPoints Kind, IReadOnlyDictionary<int, int> Points) : HeroAddonAction(Group);
public sealed record ResetHeroAddonPoints(int Group, HeroAddonPoints Kind) : HeroAddonAction(Group);

public sealed record HeroAddonRankResult(int SuccessType, int AddPoint, int? TotalTryCount = null, int? TotalAddPoint = null);
public sealed record HeroAddonResult(long Now, JsonObject Hero, JsonObject Ugi, JsonObject Aro,
    JsonObject[]? Items, HeroAddonRankResult? Rank);

public sealed class HeroAddonService(IHeroGrowthAccountStore accounts, HeroAddonContent content,
    HeroGrowthContent growth, HigherGrowthContent higher, Func<int, int>? draw = null)
{
    public Task<HeroAddonResult?> ExecuteAsync(AccountSession session, HeroAddonAction action, string? request,
        CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<HeroAddonResult>(session, async (account, receipts, now, token) =>
        {
            var identity = request is null ? null : "hero-addon:" + request;
            if (identity is not null && await receipts.FindAsync(identity, token) is { } previous)
                return JsonSerializer.Deserialize<HeroAddonResult>(previous.ValueJson, JsonSerializerOptions.Web);

            var result = Apply(account, action, now);
            if (result is not null && identity is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = identity,
                    ValueJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
            return result;
        }, cancellationToken);

    private HeroAddonResult? Apply(Account account, HeroAddonAction action, long now)
    {
        if (!content.Groups.TryGetValue(action.Group, out var group)) return null;
        var hero = account.Characters.FirstOrDefault(row => higher.Heroes.TryGetValue(row.CharacterId, out var form)
            && form.Group == action.Group && form.Tier == content.RequiredTier);
        if (hero is null) return null;
        var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
        var addon = details["addon"] as JsonObject;
        var level = (int?)addon?["level"] ?? 0;
        var materials = new List<AccountItem>();
        HeroAddonRankResult? rank = null;

        switch (action)
        {
            case OpenHeroAddon when level == 0:
                if (details["addon"] is not null && addon is null) return null;
                if (!Spend(account, group.Price.Coin, group.Price.Materials, materials)) return null;
                if (addon is null)
                {
                    addon = new JsonObject();
                    details["addon"] = addon;
                }
                addon["level"] = 1;
                addon["enchantPoint"] = 0;
                addon["addonStat"] = InitialPoints(content.Stats.Keys.Order());
                addon["addonSkill"] = InitialPoints(content.SkillGroups[group.SkillGroup]);
                break;
            case EnchantHeroAddon enchant when addon is not null && content.Levels.ContainsKey(level):
                if (!Enchant(account, addon, level, enchant.TargetLevel, materials)) return null;
                break;
            case RankUpHeroAddon breakthrough when addon is not null && content.Levels.ContainsKey(level):
                rank = RankUp(account, addon, level, breakthrough.Automatic, materials);
                if (rank is null) return null;
                break;
            case SelectHeroAddonPoints selection when addon is not null && content.Levels.TryGetValue(level, out var current):
                if (!Select(addon, group, current, selection)) return null;
                break;
            case ResetHeroAddonPoints reset when addon is not null && content.Levels.ContainsKey(level):
                if (addon[PointsField(reset.Kind)] is not JsonArray resetPoints) return null;
                foreach (var row in resetPoints.OfType<JsonObject>().Where(row => KnownPoint(group, reset.Kind, (int?)row["id"] ?? 0)))
                    row["lv"] = 0;
                CurrencyChanges.Spend(account, "gcoin", reset.Kind == HeroAddonPoints.Stat
                    ? content.StatResetPrice : content.SkillResetPrice);
                break;
            default:
                return null;
        }

        hero.DetailsJson = details.ToJsonString();
        JsonObject[]? items = action is OpenHeroAddon or EnchantHeroAddon or RankUpHeroAddon
            ? materials.DistinctBy(row => row.InstanceId).Select(InventoryChanges.ProjectItem).ToArray()
            : null;
        return new HeroAddonResult(now, HeroGrowthService.Snapshot(hero), CurrencyChanges.Project(account),
            HeroAgentGrowth.Snapshot(account, growth), items, rank);
    }

    private bool Enchant(Account account, JsonObject addon, int level, int target, List<AccountItem> materials)
    {
        if (target <= level || !content.Levels.ContainsKey(target)) return false;
        var steps = Enumerable.Range(level + 1, target - level).Select(next => content.Levels[next]).ToArray();
        if (steps.Any(step => step.Outcomes.Length != 0)) return false;
        if (!Spend(account, steps.Sum(step => step.Price.Coin), steps.SelectMany(step => step.Price.Materials), materials))
            return false;
        addon["level"] = target;
        return true;
    }

    private HeroAddonRankResult? RankUp(Account account, JsonObject addon, int level, bool automatic,
        List<AccountItem> materials)
    {
        if (!content.Levels.TryGetValue(level + 1, out var step) || step.Outcomes.Length == 0) return null;
        var gold = account.Balances.Single(row => row.Resource == "gcoin");
        var points = (int?)addon["enchantPoint"] ?? 0;
        var tries = 0;
        var earned = 0;
        HeroAddonOutcome? outcome = null;
        do
        {
            // The client checks the first attempt. During an automatic run it
            // spends the available resources until the next level is reached.
            if (automatic && gold.Amount < step.Price.Coin) break;
            if (!Spend(account, step.Price.Coin, step.Price.Materials, materials)) break;
            outcome = Roll(step.Outcomes);
            tries++;
            earned += outcome.Points;
            points += outcome.Points;
        } while (automatic && points < content.PointLimit);
        if (outcome is null) return null;
        if (points >= content.PointLimit)
        {
            addon["level"] = level + 1;
            points = 0;
        }
        addon["enchantPoint"] = points;
        return new HeroAddonRankResult(outcome.SuccessType, outcome.Points,
            automatic ? tries : null, automatic ? earned : null);
    }

    private HeroAddonOutcome Roll(HeroAddonOutcome[] outcomes)
    {
        var roll = draw?.Invoke(content.PointLimit) ?? RandomNumberGenerator.GetInt32(content.PointLimit);
        foreach (var outcome in outcomes)
        {
            roll -= outcome.Weight;
            if (roll < 0) return outcome;
        }
        throw new InvalidDataException("Elite gear outcome weights do not cover the draw.");
    }

    private bool Select(JsonObject addon, HeroAddonGroup group, HeroAddonLevel level, SelectHeroAddonPoints selection)
    {
        if (addon[PointsField(selection.Kind)] is not JsonArray allocations) return false;
        var caps = selection.Kind == HeroAddonPoints.Stat ? content.Stats : content.SkillCaps;
        if (selection.Points.Any(pair => !KnownPoint(group, selection.Kind, pair.Key) ||
                                         pair.Value > caps[pair.Key])) return false;
        var maximum = selection.Kind == HeroAddonPoints.Stat ? level.StatPoints : level.SkillPoints;
        var owned = allocations.OfType<JsonObject>().ToDictionary(row => (int)row["id"]!);
        var sum = owned.Values.Where(row => !selection.Points.ContainsKey((int)row["id"]!)).Sum(row => (long)(int)row["lv"]!);
        if (sum + selection.Points.Values.Sum(point => (long)point) > maximum) return false;
        foreach (var (id, point) in selection.Points)
        {
            if (owned.TryGetValue(id, out var row)) row["lv"] = point;
            else allocations.Add(Point(id, point));
        }
        return true;
    }

    private bool KnownPoint(HeroAddonGroup group, HeroAddonPoints kind, int id) =>
        kind == HeroAddonPoints.Stat ? content.Stats.ContainsKey(id) : content.SkillGroups[group.SkillGroup].Contains(id);

    private static string PointsField(HeroAddonPoints kind) => kind == HeroAddonPoints.Stat ? "addonStat" : "addonSkill";
    private static JsonArray InitialPoints(IEnumerable<int> ids) => new(ids.Select(id => Point(id, 0)).ToArray());
    private static JsonObject Point(int id, int level) => new() { ["id"] = id, ["lv"] = level };

    private static bool Spend(Account account, int coin, IEnumerable<EquipmentMaterial> requirements, List<AccountItem> changed)
    {
        var serials = account.Items.OrderBy(row => row.InstanceId).Select(row => row.InstanceId).ToArray();
        if (GrowthMaterials.SelectMaterials(account, serials, requirements) is not { } materials) return false;
        foreach (var (item, quantity) in materials)
        {
            InventoryChanges.Consume(account, item, quantity);
            changed.Add(item);
        }
        CurrencyChanges.Spend(account, "gcoin", coin);
        return true;
    }
}
