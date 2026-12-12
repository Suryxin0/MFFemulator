using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Server.Protocol;

public sealed class LoginResponses(StartupResponses responses)
{
    public JsonObject Project(string operation, Account account, long now)
    {
        var response = responses.Login(operation, now);
        var desc = response["desc"]!.AsObject();
        var progress = account.Progress.ToDictionary(x => x.Name, x => x.ValueJson, StringComparer.Ordinal);
        var ugi = JsonNode.Parse(progress["ugi"])!.AsObject();
        foreach (var balance in account.Balances) ugi[balance.Resource] = balance.Amount;
        desc["ugi"] = ugi;

        if (operation == "Login2")
        {
            desc["cardContents"] = JsonNode.Parse(progress["cardContents"]);
            return response;
        }

        var profile = JsonNode.Parse(progress["accountInfo"])!.AsObject();
        profile["nick"] = Convert.ToBase64String(Encoding.UTF8.GetBytes($"Agent{account.Id}"));
        profile["llTime"] = now;
        profile["coin"] = ugi["gcoin"]!.DeepClone();
        profile["cash"] = ugi["gcashFree"]!.GetValue<long>() + ugi["gcashPay"]!.GetValue<long>();
        profile["e"] = ugi["ge"]!.DeepClone();
        profile["maxE"] = ugi["gmaxE"]!.DeepClone();
        profile["eCTime"] = ugi["geCTime"]!.DeepClone();
        desc["accountInfo"] = profile;

        desc["heroList"] = new JsonArray(account.Characters.OrderBy(x => x.CharacterId).Select(character =>
        {
            var value = JsonNode.Parse(character.DetailsJson)!.AsObject();
            value["id"] = character.CharacterId;
            value["lv"] = character.Level;
            value["exp"] = character.Experience;
            return (JsonNode)value;
        }).ToArray());
        desc["inventory"] = new JsonArray(account.Items.OrderBy(x => x.InstanceId).Select(item =>
        {
            var value = JsonNode.Parse(item.DetailsJson)!.AsObject();
            value["isn"] = item.InstanceId;
            value["id"] = item.ItemId;
            value["type"] = item.ItemType;
            value["qty"] = item.Quantity;
            return (JsonNode)value;
        }).ToArray());
        foreach (var field in new[] { "tutorials", "introTutorialSkip", "afterTutorialBranch", "maxis", "stagePlayInfo" })
        {
            desc[field] = JsonNode.Parse(progress[field]);
        }
        return response;
    }
}
