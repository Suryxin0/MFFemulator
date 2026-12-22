using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class EventDiceRequests(AccountAdministration accounts, AccountResponses responses,
    TimedActivityContent activities, EventDiceContent content)
{
    private const int EventKind = 59;
    private const string InfoField = "userEventDiceGameInfo";
    private static readonly string[] LobbyFields =
    [
        "applyStoryMode", "shadowLandOpenYN", "teamBattleArenaOpenYN", "probVersion", "eqInfo", "nslc",
        "webShopQuickLink", "ugi", "shadowLandChallengeOpenYN", "webShopLink", "aro", "warZoneOpenYN",
    ];

    public async Task<JsonObject?> HandleAsync(AccountSession session, IReadOnlyDictionary<string, string> fields,
        long now, CancellationToken token)
    {
        if (!Number(fields, "eventID", out var id) || activities.FindActive(id, now) is not { Kind: EventKind } activity ||
            content.Find(activity.ClientGroup) is not { } group ||
            await accounts.LoadGameAccountAsync(session, token) is not { } account)
            return null;

        var lobby = responses.Project("Login2", account, now)["desc"]!.AsObject();
        var desc = new JsonObject();
        foreach (var field in LobbyFields)
            if (lobby.TryGetPropertyValue(field, out var value)) desc[field] = value?.DeepClone();
        desc[InfoField] = Info(account, activity, group);
        desc["achievement"] = new JsonArray();
        return Reply(now, desc);
    }

    public void WriteLogin(JsonObject desc, Account account, long now)
    {
        var activity = activities.Active(now).FirstOrDefault(row => row.Kind == EventKind);
        if (activity is not null && content.Find(activity.ClientGroup) is { } group)
            desc[InfoField] = Info(account, activity, group);
    }

    private static JsonObject Info(Account account, TimedActivityDefinition activity, EventDiceGroup group)
    {
        if (account.Progress.SingleOrDefault(row => row.Name == InfoField) is { } saved &&
            JsonNode.Parse(saved.ValueJson) is JsonObject info && (int?)info["eventNo"] == activity.Id &&
            (int?)info["eventGroupID"] == group.Id)
            return info;

        return new JsonObject
        {
            ["eventNo"] = activity.Id,
            ["eventGroupID"] = group.Id,
            ["heroLocation"] = group.HeroStart,
            ["villainLocation"] = group.VillainStart,
            ["villainReverseChaseCount"] = 0,
            ["heroTotalChaseCount"] = 0,
            ["heroFinishCount"] = 0,
            ["villainFinishCount"] = 0,
            ["diceBuyCount"] = 0,
            ["heroFinishRewardList"] = new JsonArray(),
            ["heroFinishPremiumRewardList"] = new JsonArray(),
        };
    }
}
