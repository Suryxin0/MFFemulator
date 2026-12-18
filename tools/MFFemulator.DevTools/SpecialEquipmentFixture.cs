using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

internal static class SpecialEquipmentFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, SpecialEquipmentContent rules,
        ItemIndexContent index)
    {
        const string name = "special-equipment";
        var id = await accounts.CreateAsync("[DEV ONLY] " + name);
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        var generator = new SpecialEquipmentService(accounts, rules, index, _ => 0);
        long heroId = 0;
        var result = await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            heroId = account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1).CharacterId;
            var stage = account.Progress.Single(x => x.Name == "stagePlayInfo");
            var state = JsonNode.Parse(stage.ValueJson)!.AsObject();
            if (state["stageClearInfo"] is not JsonArray clears)
                state["stageClearInfo"] = clears = new JsonArray();
            if (!clears.Any(x => (int?)x?["id"] == rules.TabStage))
                clears.Add(new JsonObject { ["id"] = rules.TabStage, ["cc"] = 1, ["br"] = 3 });
            stage.ValueJson = state.ToJsonString();
            account.Progress.Add(new AccountProgress { AccountId = id, Name = "developmentScenario",
                ValueJson = new JsonObject { ["name"] = name, ["synthetic"] = true,
                    ["notice"] = "Artificial Dispatch prerequisite and supplies. Not a natural clear." }.ToJsonString() });
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = 10_000;
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 25_000_000;
            var items = index.Items.ToDictionary(x => x.ItemId);
            void Stack(int itemId, int count)
            {
                var definition = items[itemId];
                InventoryChanges.Add(account, itemId, definition.ItemType, definition.MaxStack, count);
            }
            Stack(rules.CoreItem, 600);
            foreach (var itemId in rules.Materials.Keys) Stack(itemId, 30);
            foreach (var itemId in rules.Tickets.Keys) Stack(itemId, 3);
            foreach (var (itemId, count) in new (int, int)[]
            {
                (201010401, 4), (202010501, 4), (203010601, 4), (204010701, 4),
                (409060000, 4), (409070000, 4), (409080000, 4),
                (417060000, 3), (417070000, 3), (417080000, 3),
            })
            {
                foreach (var item in InventoryChanges.Add(account, itemId, SpecialEquipmentService.InventoryType, 1, count))
                {
                    var value = JsonNode.Parse(item.DetailsJson)!.AsObject();
                    value["opt"] = generator.GenerateOptions(itemId);
                    item.DetailsJson = value.ToJsonString();
                }
            }
            return new JsonObject();
        });
        if (result is null || heroId == 0) throw new InvalidOperationException("Special equipment fixture did not persist.");
        // This fixture does not change hero growth. Manifest display reads the original hero.
        var saved = await accounts.LoadGameAccountAsync(session);
        var hero = saved!.Characters.Single(x => x.CharacterId == heroId);
        var fields = JsonNode.Parse(hero.DetailsJson)!;
        return new(id, name, (int?)fields["tier"] ?? 1, hero.Level, (int?)fields["pg"] ?? 0, 0, heroId);
    }
}
