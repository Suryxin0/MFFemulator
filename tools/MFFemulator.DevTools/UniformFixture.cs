using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

internal static class UniformFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, HigherGrowthContent heroes,
        HeroGrowthContent basic, UniformContent rules, ItemIndexContent items)
    {
        const int captain = 1, linkedHero = 15, seasonalHero = 88;
        const int mainUniform = 10100001, seasonalToken = 449;
        var id = await accounts.CreateAsync("[DEV ONLY] uniform");
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        long heroId = 0;
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            foreach (var group in new[] { linkedHero, seasonalHero })
            {
                var target = heroes.Heroes.Values.Single(x => x.Group == group && x.Tier == 1 && x.Grade == 6 && x.Uniform == 0);
                var hero = basic.Summons[group].Hero.DeepClone().AsObject();
                hero.Remove("id"); hero.Remove("lv"); hero.Remove("exp");
                hero["grade"] = target.Grade; hero["cosID"] = 0;
                hero["mLv"] = target.MaximumLevel; hero["aLv"] = 6;
                hero["skill"] = new JsonArray(target.Skills.Take(6).Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
                account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = target.Id,
                    Level = target.MaximumLevel, Experience = 0, DetailsJson = hero.ToJsonString() });
            }
            heroId = account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == captain).CharacterId;
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 100_000_000;
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = 10_000;
            var lookup = items.Items.ToDictionary(x => x.ItemId);
            var ids = rules.Consumables.Keys
                .Concat(rules.Upgrades.Values.Where(x => x.Group == mainUniform).SelectMany(x => x.Materials).Select(x => x.Id))
                .Append(seasonalToken).Where(i => i > 0).Distinct();
            foreach (var itemId in ids)
            {
                var item = lookup[itemId];
                var amount = item.ItemType == 303 ? 200 : itemId == seasonalToken ? 2 :
                    UniformService.HandlesItem(item.ItemType) ? 2 : 1000;
                InventoryChanges.Add(account, itemId, item.ItemType, item.MaxStack, amount);
            }
            account.Progress.Add(new AccountProgress { AccountId = id, Name = "developmentScenario",
                ValueJson = new JsonObject { ["name"] = "uniform", ["synthetic"] = true,
                    ["notice"] = "Artificial heroes, balances and materials; no natural grant implied." }.ToJsonString() });
            return new JsonObject();
        });
        return new(id, "uniform", 2, 60, 0, 20, heroId);
    }
}
