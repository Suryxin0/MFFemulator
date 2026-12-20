using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Warzone;

public interface IWarzoneAccountStore
{
    Task<T?> ExecuteWarzoneAsync<T>(AccountSession session,
        Func<Account, IStoryRunStore, IHeroGrowthReceiptStore, IWarzonePeerStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken token) where T : class;
}

public interface IWarzonePeerStore
{
    Task<Account[]> WithWarzoneStateAsync(CancellationToken token);
    Task<WarzonePeer?> FindAsync(long id, CancellationToken token);
}
