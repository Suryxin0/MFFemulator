using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

internal static class ComicCardFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, ComicCardContent rules)
    {
        const string name = "comic-card";
        var id = await accounts.CreateAsync("[DEV ONLY] " + name);
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        long heroId = 0;
        var result = await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            heroId = account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1).CharacterId;
            account.Progress.Add(new AccountProgress { AccountId = id, Name = "developmentScenario",
                ValueJson = new JsonObject { ["name"] = name, ["synthetic"] = true,
                    ["notice"] = "Artificial comic-card inventory only; no shop/drops or natural collection proof." }.ToJsonString() });
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = 10_000;
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 5_000_000;
            void Add(int itemId, int quality, int count)
            {
                foreach (var item in InventoryChanges.Add(account, itemId, ComicCardService.ItemType, 1, count))
                {
                    var fields = JsonNode.Parse(item.DetailsJson)!.AsObject();
                    fields["enLv"] = quality;
                    fields["opt"] = rules.FixtureOptions(itemId, quality);
                    item.DetailsJson = fields.ToJsonString();
                }
            }
            foreach (var item in rules.Books.OrderBy(x => x.Key).First().Value.Items) Add(item, 4, 1);
            Add(300000021, 1, 2);
            Add(300000031, 2, 2);
            Add(300000041, 3, 2);
            Add(300000014, 3, 8);
            Add(300000015, 3, 4);
            Add(300000466, 4, 1);
            foreach (var conversion in rules.Conversions.Where(x => x.Grade == rules.MaxGrade || !x.Premium && x.Grade is 4 or 5))
                InventoryChanges.Add(account, conversion.ItemId, conversion.Premium ? 139 : 130, 999,
                    conversion.Grade == rules.MaxGrade && !conversion.Premium ? 40 : 15);
            InventoryChanges.Add(account, rules.CoreItem, 127, 999, 15_000);
            foreach (var ticket in rules.ReawakenTickets.Where(x => x.Value is 1 || x.Value == rules.MaxGrade))
                InventoryChanges.Add(account, ticket.Key, ComicCardService.ReawakenTicketType, 999, 2);
            return new JsonObject();
        });
        if (result is null || heroId == 0) throw new InvalidOperationException("Comic-card fixture did not persist.");
        var saved = await accounts.LoadGameAccountAsync(session);
        var hero = saved!.Characters.Single(c => c.CharacterId == heroId);
        return new(id, name, (int?)JsonNode.Parse(hero.DetailsJson)?["tier"] ?? 1, hero.Level, 0, 0, heroId);
    }
}
