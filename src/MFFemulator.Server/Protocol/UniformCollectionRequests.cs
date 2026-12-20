using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class UniformCollectionRequests(UniformCollectionService collections)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        if (!Number(fields, "collectionGroupID", out var group)) return Task.FromResult<JsonObject?>(null);
        var fingerprint = MutationFingerprint.For(fields);
        if (operation == "GetCostumeCollectionCompleteReward")
            return collections.ClaimAsync(session, fingerprint, group, Respond, token);
        if (!Number(fields, "registerCostumeID", out var required) || !Number(fields, "heroGroupID", out var hero) ||
            !Number(fields, "costumeID", out var owned)) return Task.FromResult<JsonObject?>(null);
        return collections.RegisterAsync(session, fingerprint, new(group, required, hero, owned), Respond, token);
    }

    public static void WriteProgress(JsonObject desc, Account account)
    {
        desc["ccList"] = UniformCollectionService.Project(account);
        if (UniformCollectionService.ProjectLimits(account) is { } limits) desc["ccLimitIDList"] = limits;
    }

    private JsonObject Respond(Account account, UniformCollectionResult result, long now)
    {
        var desc = new JsonObject { ["collectionGroupID"] = result.Group, ["ccList"] = UniformCollectionService.Project(account) };
        if (result.Claimed)
        {
            desc["isSendMail"] = result.Mailed;
            desc["rewardList"] = result.Reward is { } reward ? RewardRows([reward]) : new JsonArray();
            desc["ugi"] = CurrencyChanges.Project(account);
            if (result.Mailed) desc["unreadMailCount"] = MailboxService.Count(account, now);
            if (result.ItemSerials is { Count: > 0 } serials)
                desc["updateItemList"] = new JsonArray(account.Items.Where(item => serials.Contains(item.InstanceId))
                    .Select(InventoryChanges.ProjectItem).ToArray());
            if (result.CostumeId is { } costumeId && collections.ProjectCostume(account, costumeId, now) is { } costume)
                desc["newCostume"] = new JsonArray(costume);
        }
        return Reply(now, desc);
    }
}
