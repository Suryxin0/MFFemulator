using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record NativeHeroShopOffer(int Group, ShopReward HeroReward, ShopReward DuplicateReward);
public sealed record NativeHeroShopGrant(JsonObject Hero, JsonObject Agent, JsonArray? Squads);

public sealed class NativeHeroShop(HeroGrowthContent growth, ItemPackageContent packages, ItemIndexContent items,
    SquadService squads)
{
    private readonly IReadOnlyDictionary<long, int> groupsByStartingHero = growth.Summons
        .Where(entry => entry.Value is { NativeTier: 2 } && (int?)entry.Value.Hero["grade"] == 1)
        .ToDictionary(entry => (long)entry.Value.Hero["id"]!, entry => entry.Key);
    private readonly IReadOnlySet<int> heroPackages = items.Items.Where(item => item.ItemType == 401 && item.ItemId == item.UseValue)
        .Select(item => item.ItemId).ToHashSet();

    public NativeHeroShopOffer? Offer(int packageId)
    {
        if (!heroPackages.Contains(packageId) ||
            packages.Packages.GetValueOrDefault(packageId) is not [{ Type: 200, Quantity: 1 } reward] ||
            !groupsByStartingHero.TryGetValue(reward.Value, out var group)) return null;
        var rule = growth.Summons[group];
        return rule.RefundQuantity > 0 ? new(group, reward, new(100, rule.MaterialId, rule.RefundQuantity)) : null;
    }

    internal ShopReward PurchaseReward(Account account, NativeHeroShopOffer offer) =>
        Find(account, offer.Group) is null ? offer.HeroReward : offer.DuplicateReward;

    internal NativeHeroShopGrant Grant(Account account, NativeHeroShopOffer offer, long now)
    {
        var before = squads.Project(account, now);
        var rule = growth.Summons[offer.Group];
        var hero = HeroGrowthService.Character(account.Id, rule.Hero);
        account.Characters.Add(hero);
        var agent = HeroAgentGrowth.Add(account, growth, growth.AgentGrowth[$"{rule.NativeTier}:1"]);
        return new(HeroGrowthService.Snapshot(hero), agent, squads.Changes(account, now, before));
    }

    internal NativeHeroShopGrant? Project(Account account, NativeHeroShopOffer offer, long now) =>
        Find(account, offer.Group) is { } hero
            ? new(HeroGrowthService.Snapshot(hero), HeroAgentGrowth.Snapshot(account, growth), squads.Project(account, now))
            : null;

    private static AccountCharacter? Find(Account account, int group) =>
        account.Characters.SingleOrDefault(hero => (int?)JsonNode.Parse(hero.DetailsJson)?["gid"] == group);
}
