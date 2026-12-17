using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;

namespace MFFemulator.Server.Protocol;

public sealed class AccountResponses(StartupResponses responses)
{
    public JsonObject Project(string operation, Account account, long now,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        var response = responses.Copy(operation == "RenewData" ? "SyncData" : operation, now);
        var desc = response["desc"]!.AsObject();
        var progress = account.Progress.ToDictionary(x => x.Name, x => x.ValueJson, StringComparer.Ordinal);
        var ugi = JsonNode.Parse(progress["ugi"])!.AsObject();
        foreach (var balance in account.Balances) ugi[balance.Resource] = balance.Amount;
        if (operation is not ("SyncData" or "RenewData")) desc["ugi"] = ugi;
        if (desc.ContainsKey("aro") && progress.TryGetValue("aro", out var agent)) desc["aro"] = JsonNode.Parse(agent);

        if (operation is "SyncData" or "RenewData")
        {
            desc["inventory"] = ProjectInventory(account);
            // 12.4.1 RenewData.LoadJson unconditionally resets this flag from
            // GetInt(..., 0). The reduced SyncData template omits it, disabling
            // material EXP even though Login enabled it and inventory is intact.
            // Reuse the version-scoped Login value; never alter player progress.
            if (operation == "RenewData")
                desc["levelupPopupTabOpenYn"] = responses.Copy("Login", now)["desc"]!["levelupPopupTabOpenYn"]!.DeepClone();
            return response;
        }

        if (operation == "ViewEnhancedHeroRank")
        {
            // Real samples echo the requested group. The old fixed hgi=1
            // associates every response with Iron Man in the client cache.
            // Score/rank remain the documented compatibility baseline until
            // their computation is independently migrated.
            if (parameters is not null && parameters.TryGetValue("hgi", out var groupText)
                && int.TryParse(groupText, out var group)) desc["hgi"] = group;
            return response;
        }
        if (operation == "AttendanceInfo") return response;

        if (operation == "GetAchievementList")
        {
            var profileState = JsonNode.Parse(progress["accountInfo"])!.AsObject();
            desc["energy"] = ugi["ge"]!.DeepClone();
            desc["maxEnergy"] = ugi["gmaxE"]!.DeepClone();
            desc["energyChargeTime"] = ugi["geCTime"]!.DeepClone();
            desc["coin"] = ugi["gcoin"]!.DeepClone();
            desc["shieldLevel"] = profileState["sLv"]!.DeepClone();
            desc["shieldExp"] = profileState["sExp"]!.DeepClone();
            foreach (var field in new[] { "chaoticStone", "friendshipPoint", "arenaTrophy" })
            {
                desc[field] = profileState[field]!.DeepClone();
            }
            return response;
        }

        if (operation == "Login2")
        {
            desc["cardContents"] = JsonNode.Parse(progress["cardContents"]);
            desc[UniformService.FirstPurchaseField] = UniformService.FirstPriceEligible(account) ? 1 : 0;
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
        if (progress.TryGetValue("costumeInfo", out var costumes))
            desc["costumeInfo"] = JsonNode.Parse(costumes);
        desc["inventory"] = ProjectInventory(account);
        foreach (var field in new[] { "tutorials", "introTutorialSkip", "afterTutorialBranch", "maxis", "stagePlayInfo" })
        {
            desc[field] = field == "stagePlayInfo" ? StoryClearProgress.Project(account) : JsonNode.Parse(progress[field]);
        }
        return response;
    }

    private static JsonArray ProjectInventory(Account account) =>
        new(account.Items.OrderBy(x => x.InstanceId).Select(item =>
        {
            var value = JsonNode.Parse(item.DetailsJson)!.AsObject();
            value["isn"] = item.InstanceId;
            value["id"] = item.ItemId;
            value["type"] = item.ItemType;
            value["qty"] = item.Quantity;
            return (JsonNode)value;
        }).ToArray());
}
