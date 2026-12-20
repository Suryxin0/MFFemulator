using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Social;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

public sealed partial class AccountAdministration : IFriendshipStore
{
    public async Task<T?> ReadFriendshipAsync<T>(AccountSession session,
        Func<IFriendshipTransaction, long, CancellationToken, Task<T?>> operation, CancellationToken token) where T : class
    {
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var valid = await db.Sessions.Where(row => row.Token == session.Token && row.AccountId == session.AccountId
                && row.Generation == session.Generation && row.PacketKey != "")
            .AnyAsync(row => db.Accounts.Any(account => account.Id == row.AccountId && account.Generation == row.Generation), token);
        if (!valid) return null;

        var result = await operation(new FriendshipTransaction(db, session), clock.GetUtcNow().ToUnixTimeSeconds(), token);
        await transaction.CommitAsync(token);
        return result;
    }

    public Task<T?> ExecuteFriendshipAsync<T>(AccountSession session,
        Func<Account, IFriendshipTransaction, IHeroGrowthReceiptStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken token) where T : class =>
        ExecuteTransactionAsync<T>(session, (account, db, now, cancellationToken) => operation(account,
            new FriendshipTransaction(db, session), new HeroGrowthReceiptStore(db, account.Id, account.Generation),
            now, cancellationToken), token);

    private sealed class FriendshipTransaction(GameDbContext db, AccountSession session) : IFriendshipTransaction
    {
        public Task<Friendship[]> CurrentPairsAsync(CancellationToken token) => db.Friendships
            .Where(pair =>
                pair.FirstAccountId == session.AccountId && pair.FirstGeneration == session.Generation &&
                db.Accounts.Any(peer => peer.Id == pair.SecondAccountId && peer.Generation == pair.SecondGeneration) ||
                pair.SecondAccountId == session.AccountId && pair.SecondGeneration == session.Generation &&
                db.Accounts.Any(peer => peer.Id == pair.FirstAccountId && peer.Generation == pair.FirstGeneration))
            .ToArrayAsync(token);

        public Task<FriendPlayer[]> PlayersAsync(long[]? accountIds, CancellationToken token)
        {
            var candidates = db.Accounts.AsNoTracking();
            if (accountIds is not null) candidates = candidates.Where(account => accountIds.Contains(account.Id));
            return candidates.OrderBy(account => account.Id).Select(account => new FriendPlayer(
                account.Id, account.Generation,
                account.Progress.Where(row => row.Name == PlayerProfile.NicknameFragment).Select(row => row.ValueJson).FirstOrDefault(),
                account.Progress.Where(row => row.Name == "accountInfo").Select(row => row.ValueJson).FirstOrDefault(),
                account.Progress.Where(row => row.Name == "aro").Select(row => row.ValueJson).FirstOrDefault(),
                account.Progress.Where(row => row.Name == "vip").Select(row => row.ValueJson).FirstOrDefault(),
                account.CreatedAt, db.Sessions
                    .Where(row => row.AccountId == account.Id && row.Generation == account.Generation)
                    .Select(row => (long?)row.CreatedAt).Max())).ToArrayAsync(token);
        }

        public Task<Account?> PublicProfileSourceAsync(long accountId, CancellationToken token) =>
            db.Accounts.AsNoTracking().AsSplitQuery().Include(account => account.Characters)
                .Include(account => account.Items).Include(account => account.Progress)
                .SingleOrDefaultAsync(account => account.Id == accountId, token);

        public Task<FriendPointGift[]> PointGiftsAsync(long dayEnding, CancellationToken token) => db.FriendPointGifts
            .Where(row => (row.SenderId == session.AccountId && row.SenderGeneration == session.Generation && row.DayEnding == dayEnding &&
                    db.Accounts.Any(account => account.Id == row.RecipientId && account.Generation == row.RecipientGeneration)) ||
                (row.RecipientId == session.AccountId && row.RecipientGeneration == session.Generation && row.Received < row.Amount &&
                    db.Accounts.Any(account => account.Id == row.SenderId && account.Generation == row.SenderGeneration)))
            .ToArrayAsync(token);

        public void Add(FriendPointGift gift) => db.FriendPointGifts.Add(gift);

        public void Add(Friendship pair) => db.Friendships.Add(pair);

        public void Remove(Friendship pair) => db.Friendships.Remove(pair);
    }
}
