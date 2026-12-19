using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Teams;

namespace MFFemulator.Server.Protocol;

public sealed class HigherGrowthResponses(TeamContent common)
{
    public JsonObject Project(HigherGrowthResult result)
    {
        var desc = result.Operation is "tier" or "potentialEnhance"
            ? common.Response["desc"]!.DeepClone().AsObject() : new JsonObject();
        foreach (var key in new[] { "heroID", "curDeck", "startIdx" }) desc.Remove(key);
        desc["hero"] = result.Operation == "tier" ? result.Hero.DeepClone() : new JsonArray(result.Hero.DeepClone());
        if (result.Operation != "potentialOpen")
            desc["item"] = new JsonArray(result.Items.Select(x => (JsonNode)new JsonObject
            { ["isn"] = x.InstanceId, ["qty"] = x.Quantity, ["lockYN"] = x.LockYN }).ToArray());
        if (result.Operation is "tier" or "potentialEnhance")
        {
            desc["ugi"] = result.Ugi.DeepClone(); desc["aro"] = result.Aro.DeepClone();
            desc["coin"] = result.Ugi["gcoin"]!.DeepClone();
        }
        if (result.Operation == "nativeLevel") desc["ugi"] = result.Ugi.DeepClone();
        if (result.Success is { } success) desc["upgradeRet"] = success ? 1 : 0;
        if (result.RepresentativeHero is { } representative) desc["repHeroId"] = representative;
        if (result.SquadProgress is { } squads) desc["updateSquadList"] = squads.DeepClone();
        return new JsonObject { ["err"] = 0, ["now"] = result.Now, ["desc"] = desc };
    }
    public JsonObject Project(HeroAwakeningResult result)
    {
        var desc = new JsonObject
        {
            ["item"] = new JsonArray(result.Items.Select(x => (JsonNode)new JsonObject
                { ["isn"] = x.InstanceId, ["qty"] = x.Quantity }).ToArray()),
            ["coin"] = result.Ugi["gcoin"]!.DeepClone(), ["ugi"] = result.Ugi.DeepClone(), ["aro"] = result.Aro.DeepClone(),
        };
        if (result.Operation == HeroAwakeningService.Transcend)
        {
            desc["hero"] = result.Hero.DeepClone();
            if (result.RepresentativeHero is { } representative) desc["repHeroId"] = representative;
        }
        else
        {
            desc["id"] = result.Hero["id"]!.DeepClone();
            desc["skill"] = result.Hero["skill"]!.DeepClone();
        }
        if (result.SquadProgress is { } squads) desc["updateSquadList"] = squads.DeepClone();
        return new JsonObject { ["err"] = 0, ["now"] = result.Now, ["desc"] = desc };
    }
}
