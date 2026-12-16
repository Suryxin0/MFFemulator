using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Teams;

namespace MFFemulator.Server.Protocol;

public sealed class EquipmentResponses(TeamContent common)
{
    public JsonObject Project(EquipmentResult result)
    {
        var desc = common.Response["desc"]!.DeepClone().AsObject();
        foreach (var key in new[] { "heroID", "curDeck", "startIdx" }) desc.Remove(key);
        desc["ugi"] = result.Ugi.DeepClone();
        desc["aro"] = result.Aro.DeepClone();
        desc["coin"] = result.Ugi["gcoin"]!.DeepClone();
        if (result.Option is { } option)
        {
            desc["flag"] = option.Flag;
            desc["heroGroupID"] = option.Group;
            desc["equipType"] = option.Slot;
            desc["prevOptType"] = option.PreviousType;
            desc["curOptType"] = option.CurrentType;
            desc["curOpt"] = result.Equipment["opt"]!.DeepClone();
            desc["deoc"] = 0;
            desc["price"] = option.Price;
            desc["totalPrice"] = option.TotalPrice;
            desc["totalTry"] = option.Attempts.Count;
            desc["autoResultList"] = new JsonArray();
            desc["loopRet"] = new JsonArray(option.Attempts.Select((type, i) => (JsonNode)new JsonObject
                { ["tcnt"] = i + 1, ["cot"] = type }).ToArray());
        }
        else
        {
            desc["equipItem"] = result.Equipment.DeepClone();
            desc["item"] = new JsonArray(result.Items.Select(x => (JsonNode)new JsonObject
                { ["isn"] = x.InstanceId, ["lockYN"] = x.LockYN, ["qty"] = x.Quantity }).ToArray());
            if (result.Operation == "equipmentAuto") desc["tryCount"] = result.TryCount;
            if (result.AddEp is { } add) desc["addEP"] = add;
            if (result.BaseEp is { } basis) desc["baseEP"] = basis;
            if (result.SuccessType is { } success) desc["successType"] = success;
        }
        return new JsonObject { ["err"] = 0, ["now"] = result.Now, ["desc"] = desc };
    }
}
