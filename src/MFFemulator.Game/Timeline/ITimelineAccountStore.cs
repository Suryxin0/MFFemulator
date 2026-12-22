using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Timeline;

public interface ITimelineAccountStore
{
    Task<T?> ReadTimelineAsync<T>(AccountSession session,
        Func<Account, ITimelineDirectory, long, CancellationToken, Task<T?>> read, CancellationToken token) where T : class;

    Task<T?> ExecuteTimelineAsync<T>(AccountSession session,
        Func<Account, ITimelineDirectory, IHeroGrowthReceiptStore, long, CancellationToken, Task<T?>> execute,
        CancellationToken token) where T : class;
}

public sealed record TimelinePlayer(Account Account, string? Alliance, long? LastLoginAt);

public interface ITimelineDirectory
{
    Task<TimelinePlayer[]> RankedPlayersAsync(CancellationToken token);
    Task<Account[]> WeeklyEntrantsAsync(CancellationToken token);
    Task<TimelinePlayer?> OpponentAsync(long accountId, CancellationToken token);
    Task<AccountItem[]> InventoryRowsAsync(int itemId, CancellationToken token);
    Task<long[]> FriendIdsAsync(CancellationToken token);
    Task<long[]> AllianceIdsAsync(CancellationToken token);
}
