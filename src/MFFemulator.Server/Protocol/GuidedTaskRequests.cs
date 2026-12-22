using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class GuidedTaskRequests(GrowthMissionService missions)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> fields, CancellationToken token)
    {
        (GuidedAction Action, string Field) route = operation switch
        {
            "SelectGrowthMission" => (GuidedAction.Select, "missionID"),
            "GetGrowthMissionAchievementReward" => (GuidedAction.Claim, "achievementID"),
            "GetGuideTipReward" => (GuidedAction.Tip, "pageID"),
            "GetShieldAcademyGuideMissionReward" => (GuidedAction.AcademyStage, ""),
            "CheckSpecificAchievement" => (GuidedAction.SkillPreview, "achievementType"),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        var id = 0;
        if (route.Field.Length > 0 && !Number(fields, route.Field, out id) ||
            route.Action == GuidedAction.SkillPreview && id != GrowthMissionService.SkillPreview)
            return Task.FromResult<JsonObject?>(null);
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        return missions.ExecuteAsync(session, route.Action, id, fingerprint,
            (account, result, now) => Project(account, route.Action, result, now), token);
    }

    public void WriteProgress(string operation, JsonObject desc, Account account)
    {
        if (missions.Progress(account).FirstOrDefault() is not JsonObject active) return;
        var container = operation == "Login" ? desc["achievementList"]?.AsObject() : desc;
        if (container is null) return;
        var field = operation == "Login" ? "progressList" : "achievement";
        if (container[field] is not JsonArray rows) container[field] = rows = [];
        var id = (int?)active["achID"];
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not JsonObject prior || (int?)prior["achID"] != id) continue;
            prior["acc"] = active["acc"]!.DeepClone();
            prior["state"] = active["state"]!.DeepClone();
            return;
        }
        rows.Add(active.DeepClone());
    }

    private static JsonObject Project(Account account, GuidedAction action, GuidedTaskResult result, long now)
    {
        var ugi = CurrencyChanges.Project(account);
        var desc = new JsonObject { ["ugi"] = ugi };
        if (action == GuidedAction.Tip)
            desc[AccountGuideService.TipRewardField] = result.Tips ?? [];
        else if (action == GuidedAction.AcademyStage)
        {
            desc["sagInfo"] = result.Academy;
            desc["newHeroList"] = result.NewHeroes ?? [];
        }
        else
        {
            desc["achievement"] = result.Progress;
            if (result.Growth is not null && action != GuidedAction.SkillPreview)
                desc[AccountGuideService.GrowthMissionField] = result.Growth;
        }
        if (result.SelectedHero is not null)
            desc[result.Recruited ? "newHeroInfo" : "changedHero"] = result.SelectedHero;
        if (result.Agent is not null) desc["aro"] = result.Agent;
        if (result.Squad is { Count: > 0 }) desc["squadList"] = result.Squad;
        if (result.Representative is { } representative) desc["rhID"] = representative;
        if (action is GuidedAction.Claim or GuidedAction.Tip or GuidedAction.AcademyStage)
        {
            desc["isSendMail"] = result.Mailed ? 1 : 0;
            desc["attachedItemList"] = RewardRows(result.Rewards.Select(row => new WarReward(row.Type, row.Value, row.Quantity)));
            desc["updateItemList"] = new JsonArray(result.Items);
            desc["unreadMailCount"] = MailboxService.Count(account, now);
        }
        if (action == GuidedAction.Claim)
        {
            if (result.Complete != 0) desc["completeAchievementID"] = result.Complete;
            var profile = JsonNode.Parse(account.Progress.Single(row => row.Name == "accountInfo").ValueJson)!;
            desc["shieldLevel"] = profile["sLv"]?.DeepClone();
            desc["shieldExp"] = profile["sExp"]?.DeepClone();
            desc["energy"] = ugi["ge"]?.DeepClone();
            desc["maxEnergy"] = ugi["gmaxE"]?.DeepClone();
            desc["energyChargeTime"] = ugi["geCTime"]?.DeepClone();
            desc["coin"] = ugi["gcoin"]?.DeepClone();
        }
        return Reply(now, desc);
    }
}
