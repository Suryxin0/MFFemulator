using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Game.Story;

using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class DispatchHandler(DispatchService dispatch, DispatchStoreService dispatchStore, AccountAdministration accounts)
{
    public static bool Handles(string operation, IReadOnlyDictionary<string, string> fields) =>
        operation is "DementionStoreInfo" or "EnterDimensionShop" or "BuyShieldGoods" or "ChangeShieldGoodsList"
            or "DispatchHeroes" or "DispatchRewardGet" ||
        operation == "UpgradeShieldMachine" && fields.GetValueOrDefault("machineID") == "4";

    public async Task<JsonObject?> ScoresAsync(AccountSession session, long now, CancellationToken cancellationToken)
    {
        var account = await accounts.LoadGameAccountAsync(session, cancellationToken);
        return account is null ? null : Reply(now, new() { ["scoreList"] = dispatch.Scores(account) });
    }

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken)
    {
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        if (operation is "DementionStoreInfo" or "EnterDimensionShop" or "BuyShieldGoods" or "ChangeShieldGoodsList"
            or "UpgradeShieldMachine")
        {
            var command = "info";
            var goods = 0;
            long version = 0;
            var flag = false;
            if (operation == "BuyShieldGoods")
            {
                if (!Number(fields, "goodsID", out goods) || !long.TryParse(fields.GetValueOrDefault("storeVersion"),
                        NumberStyles.None, CultureInfo.InvariantCulture, out version)) return Task.FromResult<JsonObject?>(null);
                command = "buy";
                flag = IsSet(fields.GetValueOrDefault("specialItem"));
            }
            else if (operation == "ChangeShieldGoodsList")
            {
                command = "refresh";
                flag = IsSet(fields.GetValueOrDefault("useToken"));
            }
            else if (operation == "UpgradeShieldMachine")
            {
                command = "upgrade";
            }
            return dispatchStore.ExecuteAsync(session, command, goods, version, flag, command == "info" ? null : fingerprint,
                DispatchStoreReply, cancellationToken);
        }
        if (operation == "DispatchHeroes")
        {
            if (!Number(fields, "chapter", out var chapter) || !fields.TryGetValue("dispatchList", out var list) ||
                Assignments(list) is not { } assignments) return Task.FromResult<JsonObject?>(null);
            return dispatch.AssignAsync(session, chapter, assignments, fingerprint,
                (row, now) => Reply(now, new() { ["dispatchChapter"] = row }), cancellationToken);
        }
        if (operation == "DispatchRewardGet")
            return Number(fields, "chapter", out var rewardChapter)
                ? dispatch.ClaimAsync(session, rewardChapter, fingerprint, DispatchClaim, cancellationToken)
                : Task.FromResult<JsonObject?>(null);
        return Task.FromResult<JsonObject?>(null);
    }

    public static void ProjectBattle(JsonObject desc, WarBattleFinished result, Account account, long now)
    {
        if (result.DispatchObjectives is { Count: > 0 } objectives) desc["updatedAchievementList"] = objectives;
        if (result.DispatchExperience is { } experience)
        {
            desc["dispatchLevel"] = experience.Level;
            desc["dispatchExp"] = experience.Experience;
            desc["addDispatchExp"] = experience.Earned;
            desc["addDispatchExpBonusRate"] = experience.BonusRate;
            desc["dispatchLevelReward"] = experience.Awards.Rewards.Count == 0
                ? new JsonObject() : DispatchItems(experience.Awards, mailed: true);
            if (experience.Awards.Rewards.Count > 0) desc["unreadMailCount"] = MailboxService.Count(account, now);
        }
    }

    private static IReadOnlyList<DispatchAssignment>? Assignments(string text)
    {
        // PacketTransfer encodes the entire slot:group list. Keep legacy
        // plaintext requests and the empty assignment used for a full reset.
        if (text.Length > 0 && !text.Contains(':'))
        {
            try { text = System.Text.Encoding.ASCII.GetString(Convert.FromBase64String(text)); }
            catch (FormatException) { return null; }
            if (!text.Contains(':')) return null;
        }
        var result = new List<DispatchAssignment>();
        foreach (var pair in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var values = pair.Split(':');
            if (values.Length != 2 || !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var slot) ||
                !int.TryParse(values[1], NumberStyles.None, CultureInfo.InvariantCulture, out var gid)) return null;
            result.Add(new(slot, gid));
        }
        return result;
    }

    private static JsonObject DispatchClaim(Account account, DispatchRewardClaim result, long now) =>
        Reply(now, new()
        {
            ["dispatchChapter"] = result.Chapter, ["reward"] = DispatchItems(result.Awards),
            ["ugi"] = CurrencyChanges.Project(account),
        });

    private static JsonObject DispatchItems(WarMissionRewards awards, bool mailed = false) => new()
    {
        ["isSendMail"] = mailed ? 1 : 0, ["attachedItemList"] = RewardRows(awards.Rewards),
        ["updateItemList"] = new JsonArray(awards.Items.Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray()),
    };

    private static JsonObject DispatchStoreReply(Account account, DispatchStoreChange change, long now)
    {
        var desc = change.Store;
        desc["ugi"] = CurrencyChanges.Project(account);
        if (change.Purchase is { } purchase)
            desc["attachList"] = RewardRows([new WarReward(100, purchase.Item, purchase.Quantity)]);
        var updates = change.Granted.Select(InventoryChanges.ProjectItem).ToDictionary(row => (long)row["isn"]!);
        foreach (var consumed in change.Consumed)
        {
            if (updates.ContainsKey(consumed.InstanceId)) continue;
            var item = account.Items.SingleOrDefault(row => row.InstanceId == consumed.InstanceId);
            updates[consumed.InstanceId] = item is not null ? InventoryChanges.ProjectItem(item) :
                new JsonObject { ["isn"] = consumed.InstanceId, ["qty"] = 0 };
        }
        if (updates.Count > 0) desc["updateItemList"] = new JsonArray(updates.Values.Cast<JsonNode>().ToArray());
        if (change.UsedToken is { } flag)
        {
            desc["isUseToken"] = flag ? 1 : 0;
            if (change.Consumed.FirstOrDefault() is { } token)
            {
                desc["tokenISN"] = token.InstanceId;
                desc["tokenQTY"] = token.Quantity;
            }
        }
        return Reply(now, desc);
    }
}
