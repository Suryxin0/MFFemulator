using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

internal sealed record CraftingHeroGrant(MailReward Reward, JsonObject? Hero = null, JsonObject? Agent = null,
    JsonArray? SquadProgress = null, long? Representative = null);

public sealed class CraftingHeroRewards(CraftingContent crafting, HigherGrowthContent heroes, HeroGrowthContent growth,
    EquipmentContent equipment, SquadService squads, ItemPackageContent? packages = null, MailboxContent? mail = null)
{
    private readonly ILookup<(int Group, int Tier, int Grade, int Uniform), HigherHero> forms =
        heroes.Heroes.Values.ToLookup(x => (x.Group, x.Tier, x.Grade, x.Uniform));

    internal bool Supports(int pool) => Choices(pool) is { Count: > 0 };
    internal bool Supports(int pool, int choice) => Choices(pool)?.ContainsKey(choice) == true;
    internal bool SupportsPackage(int package, int choice) => mail?.PackageHeroes.GetValueOrDefault(package)?.ContainsKey(choice) == true;

    private IReadOnlyDictionary<int, CraftingHeroChoice>? Choices(int pool) =>
        crafting.HeroChoices.GetValueOrDefault(pool) ?? packages?.ShopHeroChoices.GetValueOrDefault(pool) ??
        mail?.HeroSelectors.GetValueOrDefault(pool);

    internal ShopReward[]? Draw(int pool) => packages?.HeroMailDraws.GetValueOrDefault(pool);

    internal CraftingHeroGrant? Grant(Account account, int pool, int choice, long now) =>
        Grant(account, Choices(pool), choice, now);

    internal CraftingHeroGrant? GrantPackage(Account account, int package, int choice, long now) =>
        Grant(account, mail?.PackageHeroes.GetValueOrDefault(package), choice, now);

    private CraftingHeroGrant? Grant(Account account, IReadOnlyDictionary<int, CraftingHeroChoice>? candidates,
        int choice, long now)
    {
        if (candidates is null || !candidates.TryGetValue(choice, out var reward) ||
            !heroes.Heroes.TryGetValue(choice, out var target) || !growth.Summons.TryGetValue(target.Group, out var summon))
            return null;

        var previous = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == target.Group);
        HigherHero? source = null;
        if (previous is not null && !heroes.Heroes.TryGetValue(previous.CharacterId, out source)) return null;
        if (source is not null && source.Tier >= target.Tier && source.Grade >= target.Grade)
            return new(new MailReward(100, reward.Fragment, reward.Refund));

        var effective = source is null ? target : forms[(target.Group, Math.Max(source.Tier, target.Tier),
            Math.Max(source.Grade, target.Grade), source.Uniform)].SingleOrDefault();
        if (effective is null) return null;
        var initial = summon.Hero;
        var value = previous is null ? initial.DeepClone().AsObject() : HeroGrowthService.Snapshot(previous);
        var level = (int)value["lv"]!;
        var experience = (long)value["exp"]!;
        var cap = effective.MaximumLevel;
        if (target.Tier >= 2)
        {
            var thirdTier = target.Tier == 3;
            var equipmentRank = heroes.Constants[thirdTier ? "REQ_INFINITY_UPGRADE_GEAR" : "REQ_POTENTIAL_SEARCH_GEAR"];
            if (!EquipmentRankChanges.CompleteBaseline(value, initial["equipments"]!.AsArray(), effective.Group,
                    equipmentRank, equipment, RandomNumberGenerator.GetInt32))
                throw new InvalidDataException("The reward hero has no complete equipment ladder.");

            value["aLv"] = heroes.Constants["REQ_POTENTIAL_SEARCH_MASTERY"];
            var potential = thirdTier ? heroes.PotentialLimits[0] + 1 : 0;
            if (!thirdTier || ((int?)value["pg"] ?? 0) < potential)
            {
                value["pg"] = potential;
                value["psp"] = 0;
                value["rpup"] = 0;
            }
            var minimum = thirdTier ? heroes.Potentials[$"{effective.Group}:{potential}"].MaximumLevel : cap;
            cap = thirdTier ? Math.Max(minimum, (int)value["mLv"]!) : minimum;
            if (!thirdTier || level <= minimum)
            {
                level = minimum;
                experience = 0;
            }
        }

        value["grade"] = effective.Grade;
        value["mLv"] = cap;
        if (value.ContainsKey("tier")) value["tier"] = effective.Tier;
        var learned = value["skill"]!.AsArray().Select(x => (int)x!).ToArray();
        value["skill"] = new JsonArray(effective.Skills.Take(6).Select((id, index) =>
        {
            var level = index < learned.Length ? Math.Max(id % 100, learned[index] % 100) : id % 100;
            return (JsonNode?)JsonValue.Create(id / 100 * 100 + level);
        }).Concat(learned.Skip(6).Select(id => (JsonNode?)JsonValue.Create(id))).ToArray());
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
}
