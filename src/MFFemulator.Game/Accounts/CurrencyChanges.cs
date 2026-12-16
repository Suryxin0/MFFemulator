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
        return updated;
    }

    public static long Spend(Account account, string resource, long cost)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cost);
        return Add(account, resource, checked(-cost));
    }

    public static JsonObject Project(Account account)
    {
        var value = JsonNode.Parse(account.Progress.Single(x => x.Name == "ugi").ValueJson)!.AsObject();
        foreach (var balance in account.Balances) value[balance.Resource] = balance.Amount;
        return value;
    }
}
