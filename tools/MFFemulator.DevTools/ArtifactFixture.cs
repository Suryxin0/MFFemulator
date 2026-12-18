using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

internal static class ArtifactFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, ArtifactContent rules,
        ItemIndexContent index, ArtifactPrimaryWeights weights)
    {
        const string name = "artifact";
        var id = await accounts.CreateAsync("[DEV ONLY] " + name);
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        var options = new ArtifactService(accounts, rules, index, weights, _ => 0);
        long heroId = 0;
        var result = await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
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
                    ["notice"] = "Artificial Dispatch proof and artifact supplies; never merge into player saves." }.ToJsonString() });
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = 10_000;
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 25_000_000;
            var items = index.Items.ToDictionary(x => x.ItemId);
            void AddStack(int itemId, int count)
            {
                var row = items[itemId];
                InventoryChanges.Add(account, itemId, row.ItemType, row.MaxStack, count);
            }
            AddStack(rules.DustItemId, 6000);
            foreach (var itemId in rules.Convert.Values.Select(x => x.ItemId).Distinct()) AddStack(itemId, 20);
            foreach (var (itemId, count, level, progress) in new (int, int, int, int)[]
            {
                (501000001, 6, 0, 0), (502000001, 6, 0, 0), (503000001, 4, 0, 0),
                (504000101, 4, 0, 0), (504000201, 4, 0, 0),
                (505000101, 2, 5, 75000), (506000101, 4, 4, 100000),
                (506000201, 3, 4, 100000), (506000101, 2, 0, 0),
            })
            {
                foreach (var item in InventoryChanges.Add(account, itemId, ArtifactService.ItemType, 1, count))
                {
                    var value = JsonNode.Parse(item.DetailsJson)!.AsObject();
                    value["enLv"] = level;
                    value["enPt"] = progress;
                    value["opt"] = options.GenerateOptions(itemId, level);
                    item.DetailsJson = value.ToJsonString();
                }
            }
            return new JsonObject();
        });
        if (result is null || heroId == 0) throw new InvalidOperationException("Artifact scenario seed was not saved.");
        return new(id, name, 2, 60, 0, 20, heroId);
    }
}
