using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Accounts;

// Existing receipt table, operation keys and generation boundaries stay unchanged.
public interface IAccountReceiptStore
{
    Task<T?> ExecuteGrowthAsync<T>(AccountSession session,
        Func<Account, IHeroGrowthReceiptStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class;
}
