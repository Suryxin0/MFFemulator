using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Social;

public interface IFriendshipStore
{
    Task<T?> ReadFriendshipAsync<T>(AccountSession session,
        Func<IFriendshipTransaction, long, CancellationToken, Task<T?>> operation, CancellationToken token) where T : class;

    Task<T?> ExecuteFriendshipAsync<T>(AccountSession session,
        Func<Account, IFriendshipTransaction, IHeroGrowthReceiptStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken token) where T : class;
}

public interface IFriendshipTransaction
{
    Task<Friendship[]> CurrentPairsAsync(CancellationToken token);
    Task<FriendPlayer[]> PlayersAsync(long[]? accountIds, CancellationToken token);
    Task<Account?> PublicProfileSourceAsync(long accountId, CancellationToken token);
    Task<FriendPointGift[]> PointGiftsAsync(long dayEnding, CancellationToken token);
    void Add(Friendship pair);
    void Add(FriendPointGift gift);
    void Remove(Friendship pair);
}
