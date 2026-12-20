using System.Text.Json.Nodes;

namespace MFFemulator.Game.Accounts;

// Arithmetic and projection only. Affordability/eligibility belongs to each
// evidenced game operation: sharing this helper must not invent a new rule.
public static class CurrencyChanges
{
    public static long Add(Account account, string resource, long delta)
    {
        var balance = account.Balances.Single(x => x.Resource == resource);
        var updated = checked(balance.Amount + delta);
        balance.Amount = updated;
        if (resource is "ge" or "gmaxE") EnergyRecovery.BalanceChanged(account);
        if (resource == "gbp" && account.BurningClock is { } clock) clock.Rules.Settle(account, clock.Now);
        return updated;
    }

    public static long Spend(Account account, string resource, long cost)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cost);
        var balance = Add(account, resource, checked(-cost));
        if (resource == "gcoin")
        {
            account.GoldSpent = checked(account.GoldSpent + cost);
            DailyAchievementEvents.Record(account, DailyAchievementActivity.GoldSpent, cost);
        }
        if (resource == "ge")
            DailyAchievementEvents.Record(account, DailyAchievementActivity.EnergySpent, cost);
        return balance;
    }

    public static bool TrySpendCrystals(Account account, long price)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(price);
        var free = account.Balances.Single(x => x.Resource == "gcashFree").Amount;
        var paid = account.Balances.Single(x => x.Resource == "gcashPay").Amount;
        var fromFree = Math.Min(free, price);
        if (paid < price - fromFree) return false;
        Spend(account, "gcashFree", fromFree);
        Spend(account, "gcashPay", price - fromFree);
        return true;
    }

    public static JsonObject Project(Account account)
    {
        var value = JsonNode.Parse(account.Progress.Single(x => x.Name == "ugi").ValueJson)!.AsObject();
        value.Remove(ShopPoints.Resource);
        foreach (var balance in account.Balances.Where(x => x.Resource != ShopPoints.Resource))
            value[balance.Resource] = balance.Amount;
        EnergyRecovery.Project(account, value);
        BurningRecovery.Project(account, value);
        return value;
    }

    public static string? RewardResource(int type) => type switch
    {
        2 => "ge", 3 => "gcoin", 4 => "gcashFree", 14 => "gcashPay", 28 => "gbp", _ => null,
    };
}
