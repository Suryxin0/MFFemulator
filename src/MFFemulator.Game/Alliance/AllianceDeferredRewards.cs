using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Alliance;

public sealed partial class AllianceBattleService
{
    private async Task QueueDeferredAllianceRewardsAsync(Account account, IAllianceDirectory directory, long now, CancellationToken token)
    {
        const string attendance = "allianceAttendancePendingRewards";
        if (AccountProgressFragments.Read(account, attendance) is JsonArray pendingAttendance &&
            RecoverRewards(account, pendingAttendance, now, "type", "value", "qty"))
            AccountProgressFragments.Save(account, attendance, pendingAttendance);
        foreach (var run in await directory.PendingBattleRewardsAsync(account.Id, account.Generation, token))
        {
            var saved = JsonNode.Parse(run.ValueJson)!;
            if (saved[RunField] is not null && saved["finish"] is JsonObject &&
                saved["earnedPendingRewardDefinitions"] is JsonArray pendingBattle &&
                RecoverRewards(account, pendingBattle, now, "Type", "Value", "Quantity"))
                run.ValueJson = saved.ToJsonString();
        }
    }

    private bool RecoverRewards(Account account, JsonArray pending, long now, string type, string value, string quantity)
    {
        const string recovered = "localDeliveredAt";
        var changed = false;
        foreach (var row in pending.OfType<JsonObject>())
        {
            if (row.ContainsKey(recovered) || !Integer(row[type], out var kind) || !Integer(row[value], out var item) ||
                !Integer(row[quantity], out var count))
                continue;
            var attachment = new MailReward(kind, item, count);
            if (!mailbox.SupportsShopReward(attachment)) continue;
            mailbox.QueueGift(account, now, attachment);
            row[recovered] = now;
            changed = true;
        }
        return changed;
    }

    private static bool Integer(JsonNode? node, out int number)
    {
        number = 0;
        return node is JsonValue value && value.TryGetValue(out number);
    }
}
