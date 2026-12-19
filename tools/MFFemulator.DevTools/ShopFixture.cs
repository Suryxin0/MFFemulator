using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

internal static class ShopFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, ItemIndexContent index)
    {
        const string name = "shop";
        var id = await accounts.CreateAsync("[DEV ONLY] " + name);
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            CurrencyChanges.Add(account, "gcashFree", 25_000);
            CurrencyChanges.Add(account, "gcoin", 5_000_000);
            ShopPoints.SetBalance(account, 10_000);
            var profile = account.Progress.Single(x => x.Name == "accountInfo");
            var data = JsonNode.Parse(profile.ValueJson)!.AsObject();
            data["friendshipPoint"] = 10_000;
            data["chaoticStone"] = 30_000;
            profile.ValueJson = data.ToJsonString();

            foreach (var (itemId, quantity) in new[]
                { (115, 50_000), (116, 50_000), (151, 50_000), (222, 50_000), (292, 50_000), (414, 50_000),
                    (347, 2) })
            {
                var item = index.Items.Single(x => x.ItemId == itemId);
                InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack, quantity);
            }
            account.Progress.Add(new AccountProgress
            {
                AccountId = account.Id,
                Name = "developmentScenario",
                ValueJson = new JsonObject { ["name"] = name, ["synthetic"] = true,
                    ["notice"] = "Artificial shop balances and tokens; no battle or stage progress was seeded." }.ToJsonString(),
            });
            return new JsonObject();
        });
        var state = await accounts.LoadGameAccountAsync(session) ?? throw new InvalidOperationException("Missing fixture account.");
        var hero = state.Characters.OrderBy(x => x.CharacterId).First();
        return new(id, name, (int?)JsonNode.Parse(hero.DetailsJson)?["tier"] ?? 1, hero.Level, 0, 0, hero.CharacterId);
    }
}
