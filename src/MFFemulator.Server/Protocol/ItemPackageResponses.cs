using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Server.Protocol;

internal static class ItemPackageResponses
{
    public static JsonObject Open(Account account, ItemPackageResult result, long now)
    {
        var reply = new JsonObject
        {
            ["err"] = 0,
            ["now"] = now,
            ["desc"] = new JsonObject
            {
                ["isn"] = result.Consumed.InstanceId,
                ["itemQty"] = result.Consumed.Quantity,
                ["ugi"] = CurrencyChanges.Project(account),
                ["updateItemList"] = new JsonArray(result.Changed.Select(x => (JsonNode)InventoryChanges.ProjectItem(x)).ToArray()),
                ["attachedItemList"] = new JsonArray(result.Rewards.Select(x => (JsonNode)new JsonObject
                {
                    ["type"] = x.Type, ["value"] = x.Value, ["qty"] = x.Quantity,
                    ["hl"] = x.Highlight, ["id"] = 0, ["orderID"] = 0,
                }).ToArray()),
            },
        };
        if (result.Consumed.ItemType is 350 or 351)
            reply["desc"]!["chargeQty"] = result.Rewards.Single().Quantity;
        return reply;
    }
}
