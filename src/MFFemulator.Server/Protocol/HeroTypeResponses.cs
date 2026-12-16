using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Teams;

namespace MFFemulator.Server.Protocol;

public sealed class HeroTypeResponses(TeamContent common)
{
    public JsonObject Project(HeroTypeResult result)
    {
        var desc = common.Response["desc"]!.DeepClone().AsObject();
        foreach (var key in new[] { "heroID", "curDeck", "startIdx" }) desc.Remove(key);
        desc["ugi"] = result.Ugi.DeepClone();
        desc["aro"] = result.Aro.DeepClone();
        desc["attrLv"] = result.Level;
        desc["heroGroupID"] = result.Group;
        if (result.Operation == "heroAttributeTicket")
        {
            desc["isn"] = result.Item.InstanceId;
            desc["qty"] = result.Item.Quantity;
        }
        else
        {
            desc["success"] = result.Success;
            desc["popup"] = new JsonObject { ["tagCode"] = new JsonArray() };
            desc["updateItem"] = new JsonArray(new JsonObject
                { ["isn"] = result.Item.InstanceId, ["qty"] = result.Item.Quantity });
        }
        return new JsonObject { ["err"] = 0, ["now"] = result.Now, ["desc"] = desc };
    }
}
