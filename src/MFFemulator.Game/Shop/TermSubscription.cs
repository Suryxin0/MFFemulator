using System.Text.Json.Nodes;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record TermSubscription(int Group, int Ability, int Duration, int Value, ShopReward Daily,
    ShopReward[] Choices, int RenewBefore, int RenewAfter, ShopReward RenewalReward)
{
    private const string Terms = "termServiceList";

    internal TermSubscriptionActivation Activation => new(Group, Ability, Duration, Value);

    internal JsonObject? Latest(Account account) => Latest(WarPaidEntitlement.TermServices(account), Ability);

    internal bool CanPurchase(Account account, long now) =>
        (long?)Latest(account)?["expireTime"] is not { } expires || expires <= checked(now + RenewBefore);

    internal bool HasRenewalReward(Account account, long now) =>
        (long?)Latest(account)?["expireTime"] is { } expires &&
        expires >= checked(now - RenewAfter) && expires <= checked(now + RenewBefore);

    internal ShopReward? Claim(JsonArray terms, int? choice, long now)
    {
        var row = Latest(terms, Ability);
        if (row is null || (long?)row["expireTime"] <= now ||
            (long?)row["rt"] is not { } lastReward || ShopService.ResetDay(lastReward) >= ShopService.ResetDay(now))
            return null;
        var reward = Daily.Type == 307 ? Choices.SingleOrDefault(row => row.Value == choice) : Daily;
        if (reward is null) return null;
        row["rt"] = now;
        row["lut"] = now;
        row["uC"] = checked(((int?)row["uC"] ?? 0) + 1);
        return reward;
    }

    internal static JsonArray Read(Account account) => WarPaidEntitlement.TermServices(account);

    internal static void Save(Account account, JsonArray terms) => AccountProgressFragments.Save(account, Terms, terms);

    internal static JsonObject? Latest(JsonArray list, int ability) => list.OfType<JsonObject>()
        .Where(row => (int?)row["abilityID"] == ability && (long?)row["expireTime"] is not null)
        .MaxBy(row => (long)row["expireTime"]!);
}

internal sealed record TermSubscriptionActivation(int Group, int Ability, int Duration, int Value)
{
    internal JsonObject Apply(Account account, long now)
    {
        var list = TermSubscription.Read(account);
        var row = TermSubscription.Latest(list, Ability);
        if (row is null)
        {
            row = new JsonObject { ["abilityID"] = Ability, ["rt"] = 0, ["uC"] = 0 };
            list.Add(row);
        }
        row["expireTime"] = checked(Math.Max(now, (long?)row["expireTime"] ?? 0) + Duration);
        row["lut"] = now;
        row["value"] = Value;
        TermSubscription.Save(account, list);
        return row;
    }
}
