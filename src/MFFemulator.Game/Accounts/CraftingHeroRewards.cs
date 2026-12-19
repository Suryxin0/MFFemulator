using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Accounts;

internal sealed record CraftingHeroGrant(MailReward Reward, JsonObject? Hero = null, JsonObject? Agent = null,
    JsonArray? SquadProgress = null, long? Representative = null);

public sealed class CraftingHeroRewards(CraftingContent crafting, HigherGrowthContent heroes, HeroGrowthContent growth,
    EquipmentContent equipment, SquadService squads)
{
    private readonly ILookup<(int Group, int Tier, int Grade, int Uniform), HigherHero> forms =
        heroes.Heroes.Values.ToLookup(x => (x.Group, x.Tier, x.Grade, x.Uniform));

    internal bool Supports(int pool) => crafting.HeroChoices.ContainsKey(pool);

    internal CraftingHeroGrant? Grant(Account account, int pool, int choice, long now)
    {
        if (!crafting.HeroChoices.TryGetValue(pool, out var candidates) || !candidates.TryGetValue(choice, out var reward) ||
            !heroes.Heroes.TryGetValue(choice, out var target)) return null;

        var previous = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == target.Group);
        HigherHero? source = null;
        if (previous is not null && !heroes.Heroes.TryGetValue(previous.CharacterId, out source)) return null;
        if (source is not null && source.Tier >= target.Tier && source.Grade >= target.Grade)
            return new(new MailReward(100, reward.Fragment, reward.Refund));

        var effective = source is null ? target : forms[(target.Group, Math.Max(source.Tier, target.Tier),
            Math.Max(source.Grade, target.Grade), source.Uniform)].SingleOrDefault();
        if (effective is null) return null;
        var initial = growth.Summons[effective.Group].Hero;
        var value = previous is null ? initial.DeepClone().AsObject() : HeroGrowthService.Snapshot(previous);
        if (!EquipmentRankChanges.CompleteBaseline(value, initial["equipments"]!.AsArray(), effective.Group,
                heroes.Constants["REQ_POTENTIAL_SEARCH_GEAR"], equipment, RandomNumberGenerator.GetInt32))
            throw new InvalidDataException("The selected hero has no complete Tier-2 equipment ladder.");

        // Match a six-star hero at the point of ordinary Tier-2 advancement.
        value["grade"] = effective.Grade;
        value["aLv"] = heroes.Constants["REQ_POTENTIAL_SEARCH_MASTERY"];
        value["mLv"] = effective.MaximumLevel;
        value["pg"] = 0;
        value["psp"] = 0;
        value["rpup"] = 0;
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
            Level = effective.MaximumLevel, Experience = 0, DetailsJson = value.ToJsonString(),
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
