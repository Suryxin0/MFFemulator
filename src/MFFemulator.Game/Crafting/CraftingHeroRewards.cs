using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

internal sealed record CraftingHeroGrant(MailReward Reward, JsonObject? Hero = null, JsonObject? Agent = null,
    JsonArray? SquadProgress = null, long? Representative = null);

public sealed class CraftingHeroRewards(CraftingContent crafting, HigherGrowthContent heroes, HeroGrowthContent growth,
    EquipmentContent equipment, SquadService squads, ItemPackageContent? packages = null, MailboxContent? mail = null,
    HeroClosureContent? closure = null)
{
    private readonly ILookup<(int Group, int Tier, int Grade, int Uniform), HigherHero> forms =
        heroes.Heroes.Values.ToLookup(x => (x.Group, x.Tier, x.Grade, x.Uniform));

    internal bool Supports(int pool) => SelectorChoices(pool) is { Count: > 0 };
    internal bool Supports(int pool, int choice) => RewardChoices(pool)?.ContainsKey(choice) == true;
    internal bool SupportsPackage(int package, int choice) => mail?.PackageHeroes.GetValueOrDefault(package)?.ContainsKey(choice) == true;

    private IReadOnlyDictionary<int, CraftingHeroChoice>? SelectorChoices(int pool) =>
        crafting.HeroChoices.GetValueOrDefault(pool) ?? packages?.ShopHeroChoices.GetValueOrDefault(pool) ??
        mail?.HeroSelectors.GetValueOrDefault(pool);

    private IReadOnlyDictionary<int, CraftingHeroChoice>? RewardChoices(int pool) =>
        SelectorChoices(pool) ?? mail?.HeroRandomRewards.GetValueOrDefault(pool);

    internal ShopReward[]? Draw(int pool) => packages?.HeroMailDraws.GetValueOrDefault(pool);

    internal CraftingHeroGrant? Grant(Account account, int pool, int choice, long now) =>
        Grant(account, RewardChoices(pool), choice, now);

    internal CraftingHeroGrant? GrantPackage(Account account, int package, int choice, long now) =>
        Grant(account, mail?.PackageHeroes.GetValueOrDefault(package), choice, now);

    internal CraftingHeroGrant? Recruit(Account account, int choice, long now) =>
        Grant(account, choice, reward: null, now);

    internal CraftingHeroGrant? AdvanceTo(Account account, int choice, long now) =>
        Grant(account, choice, reward: null, now, advance: true);

    private CraftingHeroGrant? Grant(Account account, IReadOnlyDictionary<int, CraftingHeroChoice>? candidates,
        int choice, long now) =>
        candidates?.TryGetValue(choice, out var reward) == true ? Grant(account, choice, reward, now) : null;

    private CraftingHeroGrant? Grant(Account account, int choice, CraftingHeroChoice? reward, long now, bool advance = false)
    {
        if (!heroes.Heroes.TryGetValue(choice, out var target) || !growth.Summons.TryGetValue(target.Group, out var summon))
            return null;

        var previous = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == target.Group);
        HigherHero? source = null;
        if (previous is not null && !heroes.Heroes.TryGetValue(previous.CharacterId, out source)) return null;
        if (source is not null && reward is null && !advance) return null;
        if (source is not null && source.Tier >= target.Tier && source.Grade >= target.Grade)
            return reward is null ? null : new(new MailReward(100, reward.Fragment, reward.Refund));

        var effective = source is null ? target : forms[(target.Group, Math.Max(source.Tier, target.Tier),
            Math.Max(source.Grade, target.Grade), source.Uniform)].SingleOrDefault();
        if (effective is null) return null;
        var initial = summon.Hero;
        var value = previous is null ? initial.DeepClone().AsObject() : HeroGrowthService.Snapshot(previous);
        var level = (int)value["lv"]!;
        var experience = (long)value["exp"]!;
        var cap = Math.Max(effective.MaximumLevel, (int)value["mLv"]!);
        if (target.Tier >= 2 && target.Grade == 6)
        {
            var equipmentRank = heroes.Constants[target.Tier switch
            {
                4 => "REQ_INFINITY_UPGRADE_GEAR_TIER4",
                3 => "REQ_INFINITY_UPGRADE_GEAR",
                _ => "REQ_POTENTIAL_SEARCH_GEAR",
            }];
            if (!EquipmentRankChanges.CompleteBaseline(value, initial["equipments"]!.AsArray(), effective.Group,
                    equipmentRank, equipment, RandomNumberGenerator.GetInt32))
                throw new InvalidDataException("The reward hero has no complete equipment ladder.");

            value["aLv"] = Math.Max((int)value["aLv"]!, heroes.Constants["REQ_POTENTIAL_SEARCH_MASTERY"]);
            var potential = reward?.Potential ?? (target.Tier == 3 ? heroes.PotentialLimits[0] + 1 : 0);
            if (((int?)value["pg"] ?? 0) < potential)
            {
                value["pg"] = potential;
                value["psp"] = 0;
                value["rpup"] = 0;
            }
            var minimum = potential > 0 ? heroes.Potentials[$"{effective.Group}:{potential}"].MaximumLevel
                : effective.MaximumLevel;
            cap = Math.Max(minimum, cap);
            if (level < minimum || level == minimum && cap == minimum)
            {
                level = minimum;
                experience = 0;
            }
        }

        value["grade"] = effective.Grade;
        value["mLv"] = cap;
        if (value.ContainsKey("tier")) value["tier"] = effective.Tier;
        value["skill"] = GrantSkills(effective, value["skill"]!.AsArray(), reward?.Potential is > 0);
        foreach (var field in new[] { "id", "lv", "exp" }) value.Remove(field);

        var hero = new AccountCharacter
        {
            AccountId = account.Id, CharacterId = effective.Id,
            Level = level, Experience = experience, DetailsJson = value.ToJsonString(),
        };
        var before = squads.Project(account, now);
        long? representative = null;
        if (previous is null) account.Characters.Add(hero);
        else representative = HeroIdentityChanges.Replace(account, previous, hero);
        var oldExp = source is null ? 0 : growth.AgentGrowth[$"{source.Tier}:{source.Grade}"];
        var agent = HeroAgentGrowth.Add(account, growth, growth.AgentGrowth[$"{effective.Tier}:{effective.Grade}"] - oldExp);
        return new(new MailReward(200, choice, 1), HeroGrowthService.Snapshot(hero), agent,
            squads.Changes(account, now, before), representative);
    }

    private JsonArray GrantSkills(HigherHero form, JsonArray learned, bool advancementBaseline)
    {
        const int awakenedSlot = 8;
        var result = new JsonArray();
        var tierFourRequiredLevel = advancementBaseline && form.Tier == 4
            ? heroes.Constants["REQ_INFINITY_UPGRADE_SKILL_TIER4"] : 0;
        foreach (var (index, id) in form.Skills.Take(6).Index())
        {
            if (id == 0) continue;
            var level = Math.Max(id % 100, (int?)learned.ElementAtOrDefault(index) % 100 ?? 0);
            if (index != 3) level = Math.Max(level, tierFourRequiredLevel);
            result.Add(id / 100 * 100 + level);
        }

        var hasAwakenedSkill = advancementBaseline && form.Skills.ElementAtOrDefault(awakenedSlot) > 0;
        var keepFrom = 6;
        if (hasAwakenedSkill)
        {
            var cap = closure?.AwakeSkillCap ??
                throw new InvalidDataException("Awakened skill data is required for this hero reward.");
            var skillBase = form.Skills[awakenedSlot] / 100;
            var previous = (int?)learned.ElementAtOrDefault(6);
            if (previous is { } priorSkill && priorSkill / 100 == skillBase)
            {
                cap = Math.Max(cap, priorSkill % 100);
                keepFrom = 7;
            }
            result.Add(skillBase * 100 + cap);
        }
        foreach (var skill in learned.Skip(keepFrom))
            result.Add(skill?.DeepClone());
        return result;
    }
}
