using System.Text.Json.Nodes;

namespace MFFemulator.Game.Accounts;

public sealed record ShopMileage(int Points, long ResetsAt);
public sealed record ShopMileageTier(int Group, int Grade, int Points, ShopReward Reward);

public sealed class PaidShopProgress(IReadOnlyList<int> vipThresholds, IReadOnlyList<ShopMileageTier> tiers,
    int firstPurchaseSelector, MailboxService mailbox)
{
    private const string VipField = "vip";
    private const string MileageField = "shopMileage";
    private const string FirstPurchaseField = "shopFirstPointPurchase";
    private const string FirstPurchaseMailField = "shopFirstPurchaseMail";

    public static bool HasFirstPurchase(Account account) => AccountProgressFragments.Read(account, FirstPurchaseField) is not null;

    public static bool HasClaimedFirstPurchase(Account account) =>
        AccountProgressFragments.Read(account, FirstPurchaseMailField) is not null;

    internal ShopReward? ClaimFirstPurchase(Account account, long now)
    {
        if (!HasFirstPurchase(account) || HasClaimedFirstPurchase(account)) return null;
        var mail = mailbox.QueueSelector(account, firstPurchaseSelector, now);
        AccountProgressFragments.Save(account, FirstPurchaseMailField, JsonValue.Create(mail));
        return new(307, firstPurchaseSelector, 1);
    }

    public static ShopMileage Mileage(Account account, long now)
    {
        var end = ShopService.EndOfMonth(now);
        var saved = AccountProgressFragments.Read(account, MileageField);
        return new((long?)saved?["resetAt"] == end ? (int?)saved?["points"] ?? 0 : 0, end);
    }

    internal void Record(Account account, int vipGain, int mileageGain, int mileageGroup, long now)
    {
        if (!HasFirstPurchase(account))
            AccountProgressFragments.Save(account, FirstPurchaseField, JsonValue.Create(now)!);
        var mileage = Mileage(account, now);
        if (mileageGain > 0)
        {
            mileage = mileage with { Points = checked(mileage.Points + mileageGain) };
            var state = AccountProgressFragments.Read(account, MileageField)?.AsObject() ?? new JsonObject();
            if ((long?)state["resetAt"] != mileage.ResetsAt) state.Remove("awarded");
            state["resetAt"] = mileage.ResetsAt;
            state["points"] = mileage.Points;
            var awarded = state["awarded"]?.AsArray() ?? new JsonArray();
            foreach (var tier in tiers.Where(x => x.Group == mileageGroup && x.Points <= mileage.Points)
                .OrderBy(x => x.Grade))
            {
                if (awarded.Any(x => (int?)x == tier.Grade) || !CanGrant(tier.Reward)) continue;
                mailbox.QueueMileageReward(account, now, Mail(tier.Reward));
                awarded.Add(tier.Grade);
            }
            if (awarded.Count > 0 && state["awarded"] is null) state["awarded"] = awarded;
            AccountProgressFragments.Save(account, MileageField, state);
        }
        if (vipGain > 0)
        {
            var vip = AccountProgressFragments.Read(account, VipField)?.AsObject() ?? new JsonObject();
            var total = checked(((int?)vip["current"] ?? 0) + vipGain);
            var level = vipThresholds.Count(threshold => total >= threshold);
            vip["current"] = total;
            vip["level"] = level;
            vip["next"] = vipThresholds[Math.Min(level, vipThresholds.Count - 1)];
            AccountProgressFragments.Save(account, VipField, vip);
        }
    }

    private bool CanGrant(ShopReward reward) => mailbox.SupportsShopReward(Mail(reward));

    private static MailReward Mail(ShopReward reward) => new(reward.Type, reward.Value, reward.Quantity, reward.Highlight, reward.Jackpot);
}
