namespace MFFemulator.Game.Accounts;

public static class ShopPoints
{
    public const string Resource = "localShopPoints";

    public static long Balance(Account account) => account.Balances
        .SingleOrDefault(x => x.Resource == Resource)?.Amount ?? 0;

    public static void SetBalance(Account account, long amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        var balance = account.Balances.SingleOrDefault(x => x.Resource == Resource);
        if (balance is not null) balance.Amount = amount;
        else account.Balances.Add(new AccountBalance { AccountId = account.Id, Resource = Resource, Amount = amount });
    }

    internal static bool TrySpend(Account account, long amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        var balance = account.Balances.SingleOrDefault(x => x.Resource == Resource);
        if (balance is null || balance.Amount < amount) return false;
        balance.Amount -= amount;
        return true;
    }
}
