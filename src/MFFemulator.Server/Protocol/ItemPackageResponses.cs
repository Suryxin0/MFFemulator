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
        var desc = reply["desc"]!.AsObject();
        if (result.Consumed.ItemType is 350 or 351) desc["chargeQty"] = result.Rewards.Single().Quantity;
        if (result.Heroes is { } heroes)
        {
            desc["newHeroList"] = heroes.DeepClone();
            desc["hero"] = heroes.Last()?.DeepClone();
        }
        if (result.Agent is { } agent) desc["aro"] = agent.DeepClone();
        if (result.Representative is { } represent) desc["repHeroId"] = represent;
        if (result.SquadProgress is { } squads) desc["updateSquadList"] = squads.DeepClone();
        if (result.Costumes is { Count: > 0 } costumes) desc["newCostume"] = costumes.DeepClone();
        if (result.Emblems is { } emblems) desc["attachEmblemList"] = WarResponses.EmblemAttachments(emblems);
        if (result.Jarvis is { } jarvis) MailboxResponses.AddJarvis(desc, jarvis);
        if (result.PendingMailCount is { } pending) desc["unreadMailCount"] = pending;
        return reply;
    }
}
