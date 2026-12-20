using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Warzone;

public sealed record WarzonePassClaim(JsonObject Pass, IReadOnlyList<WarReward> Awards, IReadOnlyList<AccountItem> Items, bool Mailed);

public sealed partial class WarzoneBattleService
{
    public Task<JsonObject?> ClaimAsync(AccountSession session, int? step, string? fingerprint,
        Func<Account, WarzonePassClaim, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteWarzoneAsync<JsonObject>(session, async (account, _, receipts, _, now, cancel) =>
        {
            var key = fingerprint is null ? null : "warzone:pass:" + fingerprint;
            if (await Replay(receipts, key, cancel) is { } replay) return replay;
            if (content.SeasonAt(now) is not { } season) return null;
            var state = State(account);
            var stats = ReadSeason(state, season.Id);
            var points = (int?)stats["points"] ?? 0;
            var claimed = stats["claimed"] as JsonArray ?? new JsonArray();
            var claimedSteps = claimed.Select(row => (int)row!).ToHashSet();
            var awards = new List<WarReward>();
            var items = new Dictionary<long, AccountItem>();
            var mailed = false;
            var eligible = content.PassRewards.Where(row => row.Group == season.RewardGroup && !row.Premium &&
                (step is null || step == row.Step) && content.PassThresholds[row.Step] <= points &&
                !claimedSteps.Contains(row.Step)).OrderBy(row => row.Step);
            foreach (var row in eligible)
            {
                if (inventory.CanGrantFixed(row.Items.Type, row.Items.Value))
                    Grant(account, row.Items, awards, items);
                else
                {
                    var mail = new MailReward(row.Items.Type, row.Items.Value, row.Items.Quantity);
                    if (!mailbox.SupportsShopReward(mail)) continue;
                    mailbox.QueueGift(account, now, mail);
                    awards.Add(row.Items);
                    mailed = true;
                }
                claimed.Add(row.Step);
            }
            if (awards.Count == 0) return null;
            if (claimed.Parent is null) stats["claimed"] = claimed;
            Save(account, state);
            var pass = PassInfo(account, season.Id)!;
            return Remember(receipts, key, respond(account, new(pass, awards, items.Values.ToArray(), mailed), now));
        }, token);

    private void Grant(Account account, WarReward reward, List<WarReward> awards, Dictionary<long, AccountItem> items)
    {
        foreach (var item in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
            items[item.InstanceId] = item;
        awards.Add(reward);
    }
}
