using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

internal static class UruFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, UruContent rules,
        ItemIndexContent items)
    {
        const string name = "uru-odin";
        var id = await accounts.CreateAsync("[DEV ONLY] " + name);
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        long heroId = 0;
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            var captain = account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1);
            heroId = captain.CharacterId;
            var stage = account.Progress.Single(x => x.Name == "stagePlayInfo");
            var state = JsonNode.Parse(stage.ValueJson)!.AsObject();
            if (state["stageClearInfo"] is not JsonArray clears)
                state["stageClearInfo"] = clears = new JsonArray();
            if (!clears.Any(x => (int?)x?["id"] == rules.UnlockStage))
                clears.Add(new JsonObject { ["id"] = rules.UnlockStage, ["cc"] = 1, ["br"] = 3 });
            stage.ValueJson = state.ToJsonString();
            account.Progress.Add(new AccountProgress { AccountId = id, Name = "developmentScenario",
                ValueJson = new JsonObject { ["name"] = name, ["synthetic"] = true,
                    ["notice"] = "Artificial Dispatch proof and materials; never merge into player saves." }.ToJsonString() });
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = 10_000;
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 25_000_000;
            var lookup = items.Items.ToDictionary(x => x.ItemId);
            var seed = rules.Items.Values.Where(x => x.Type == 108 && x.Grade is 4 or 5 or 6)
                .Select(x => (x.Id, 40))
                .Concat(new (int, int)[] { (31000106, 12), (31000107, 12), (31000206, 12), (31000208, 6) })
                .Concat(rules.Tickets.Select(x => (x, 6)))
                .Concat(rules.Awaken.Values.Select(x => x.Dust).Distinct().Select(x => (x, 6000)));
            foreach (var (item, count) in seed)
            {
                var row = lookup[item];
                InventoryChanges.Add(account, item, row.ItemType, row.MaxStack, count);
            }
            return new JsonObject();
        });
        return new(id, name, 2, 60, 0, 20, heroId);
    }
}
