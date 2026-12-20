using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;

namespace MFFemulator.Server.Protocol;

public sealed class HeroGrowthResponses(string path)
{
    private readonly JsonObject shapes = JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    public JsonObject BonusRates(long now) => new() { ["err"] = 0, ["now"] = now,
        ["desc"] = new JsonObject { ["heroExpBonusRate"] = 0, ["heroCostumeExpBonusRate"] = 0,
            ["nslc"] = shapes["summon"]!["nslc"]!.DeepClone() } };

    public static JsonObject Ticket(HeroGrowthResult result)
    {
        var ticket = result.Items.Single();
        var desc = new JsonObject
        {
            ["isn"] = ticket.InstanceId, ["qty"] = ticket.Quantity, ["id"] = result.Hero["id"]!.DeepClone(),
            ["aro"] = result.Aro.DeepClone()
        };
        if (result.Operation == "mastery-ticket") desc["aLv"] = result.Hero["aLv"]!.DeepClone();
        else
        {
            desc["grade"] = result.Hero["grade"]!.DeepClone();
            desc["mLv"] = result.Hero["mLv"]!.DeepClone();
            desc["skill"] = string.Join(',', result.Hero["skill"]!.AsArray().Select(x => (int)x!));
            desc["updateItems"] = new JsonArray(new JsonObject { ["isn"] = ticket.InstanceId, ["qty"] = ticket.Quantity });
            if (result.RepresentativeHero is { } representative) desc["repHeroId"] = representative;
        }
        return new JsonObject { ["err"] = 0, ["now"] = result.Now, ["desc"] = desc };
    }

    public JsonObject Project(HeroGrowthResult result)
    {
        var name = result.Operation switch { "rank" => "EvolveHeroMulti", "mastery" => "AwakenHeroMulti", _ => result.Operation };
        var desc = shapes[name]!.DeepClone().AsObject();
        desc["ugi"] = result.Ugi.DeepClone();
        desc["aro"] = result.Aro.DeepClone();
        if (result.RepresentativeHero is { } representative) desc["repHeroId"] = representative;
        if (result.SquadProgress is { } squads) desc["updateSquadList"] = squads.DeepClone();
        if (result.Operation == "summon")
        {
            foreach (var field in result.Hero) desc[field.Key] = field.Value?.DeepClone();
            desc["isn"] = result.Items[0].InstanceId;
            desc["itemQty"] = result.Items[0].Quantity;
        }
        else if (result.Operation == "rank")
        {
            foreach (var key in new[] { "id", "mLv", "grade" }) desc[key] = result.Hero[key]!.DeepClone();
            desc["skill"] = string.Join(',', result.Hero["skill"]!.AsArray().Select(x => (int)x!));
            desc["coin"] = result.Ugi["gcoin"]!.DeepClone();
            desc["updateItems"] = new JsonArray(result.Items.Select(x => (JsonNode)new JsonObject
            { ["isn"] = x.InstanceId, ["qty"] = x.Quantity, ["lockYN"] = x.LockYN }).ToArray());
        }
        else if (result.Operation == "mastery")
        {
            foreach (var key in new[] { "id", "aLv" }) desc[key] = result.Hero[key]!.DeepClone();
            desc["mISN"] = result.MapIsn; desc["mQty"] = result.MapQuantity;
            desc["aISN"] = result.MaterialIsn; desc["aQty"] = result.MaterialQuantity;
            desc["coin"] = result.Ugi["gcoin"]!.DeepClone();
        }
        else
        {
            desc["hero"] = new JsonArray(result.Hero.DeepClone());
            desc["item"] = new JsonArray(result.Items.Select(x => (JsonNode)new JsonObject
            { ["isn"] = x.InstanceId, ["qty"] = x.Quantity }).ToArray());
            var bonus = new JsonObject();
            foreach (var key in new[] { "bts", "btr", "bab", "bbc", "btv", "hgi", "bve", "bdr", "bbp", "bas", "btnu", "btru", "bgb" })
                bonus[key] = 0;
            bonus["hgi"] = result.Hero["gid"]!.DeepClone();
            desc["bonusEXPList"] = new JsonArray(bonus);
        }
        return new JsonObject { ["err"] = 0, ["now"] = result.Now, ["desc"] = desc };
    }
}
