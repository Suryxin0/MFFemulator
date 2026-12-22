using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

internal sealed class PassAwards(RewardInventory inventory, MailboxService mailbox)
{
    public List<ShopReward> Rewards { get; } = [];
    public Dictionary<long, AccountItem> Items { get; } = [];
    public bool Mailed { get; private set; }

    public bool Grant(Account account, IReadOnlyList<ShopReward> rewards, long now)
    {
        if (rewards.Count == 0 || rewards.Any(reward => !Supports(reward))) return false;
        foreach (var reward in rewards)
        {
            if (inventory.CanGrantFixed(reward.Type, reward.Value))
                foreach (var item in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
                    Items[item.InstanceId] = item;
            else
            {
                var attachment = Mail(reward);
                for (var copy = 0; copy < (reward.Type is 300 or 307 ? reward.Quantity : 1); copy++)
                    mailbox.QueueGift(account, now, attachment);
                Mailed = true;
            }
            Rewards.Add(reward);
        }
        return true;
    }

    private bool Supports(ShopReward reward) => reward.Quantity > 0 &&
        (inventory.CanGrantFixed(reward.Type, reward.Value) || mailbox.SupportsShopReward(Mail(reward)));

    private static MailReward Mail(ShopReward reward) => new(reward.Type, reward.Value,
        reward.Type is 300 or 307 ? 1 : reward.Quantity, reward.Highlight, reward.Jackpot);
}
