using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Timeline;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

public sealed partial class AccountAdministration : ITimelineAccountStore
{
    public Task<T?> ExecuteTimelineAsync<T>(AccountSession session,
        Func<Account, ITimelineDirectory, IHeroGrowthReceiptStore, long, CancellationToken, Task<T?>> execute,
        CancellationToken token) where T : class => ExecuteTransactionAsync<T>(session, (account, db, now, ct) =>
        execute(account, new TimelineDirectory(db, session), new HeroGrowthReceiptStore(db, account.Id, account.Generation), now, ct), token);

    public async Task<T?> ReadTimelineAsync<T>(AccountSession session,
        Func<Account, ITimelineDirectory, long, CancellationToken, Task<T?>> read, CancellationToken token) where T : class
    {
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await db.Sessions.AsNoTracking().AnyAsync(row => row.Token == session.Token &&
                row.AccountId == session.AccountId && row.Generation == session.Generation && row.PacketKey != "", token))
            return null;
        var viewer = await db.Accounts.AsNoTracking().AsSplitQuery().Include(account => account.Balances)
            .Include(account => account.Progress).SingleOrDefaultAsync(account =>
                account.Id == session.AccountId && account.Generation == session.Generation, token);
        if (viewer is null) return null;
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        SettleResources(viewer, now);
        var result = await read(viewer, new TimelineDirectory(db, session), now, token);
        await transaction.CommitAsync(token);
        return result;
    }

    private sealed class TimelineDirectory(GameDbContext db, AccountSession session) : ITimelineDirectory
    {
        public Task<Account[]> WeeklyEntrantsAsync(CancellationToken token) => db.Accounts.AsSplitQuery()
            .Where(account => account.Progress.Any(row => row.Name == TimelineState.ProgressField))
            .Include(account => account.Progress).ToArrayAsync(token);

        public Task<AccountItem[]> InventoryRowsAsync(int itemId, CancellationToken token) =>
            db.Accounts.AsNoTracking().Where(account => account.Id == session.AccountId && account.Generation == session.Generation)
                .SelectMany(account => account.Items.Where(item => item.ItemId == itemId))
                .OrderBy(item => item.InstanceId).ToArrayAsync(token);

        private IQueryable<long> MembersOf(long alliance) =>
            from members in db.AllianceMemberships
            join account in db.Accounts on new { Id = members.AccountId, members.Generation }
                equals new { account.Id, account.Generation }
            where members.AllianceId == alliance && members.Role != AllianceRole.Applicant &&
                db.Alliances.Any(row => row.Id == alliance && row.DisbandedAt == null)
            select members.AccountId;

        public async Task<TimelinePlayer[]> RankedPlayersAsync(CancellationToken token)
        {
            var rows = await db.Accounts.AsNoTracking().AsSplitQuery()
                .Where(account => account.Progress.Any(progress => progress.Name == TimelineState.ProgressField))
                .Include(account => account.Characters)
                .Include(account => account.Progress.Where(progress => progress.Name == TimelineState.ProgressField ||
                    progress.Name == "accountInfo" || progress.Name == "vip" || progress.Name == PlayerProfile.NicknameFragment))
                .ToArrayAsync(token);
            var ids = rows.Select(account => account.Id).ToArray();
            var names = await KnownAllianceNamesAsync(ids, token);
            var logins = await (
                from record in db.Sessions
                join account in db.Accounts on new { Id = record.AccountId, record.Generation }
                    equals new { account.Id, account.Generation }
                where ids.Contains(account.Id)
                group record by account.Id into history
                select new { Id = history.Key, Time = history.Max(record => record.CreatedAt) })
                .ToDictionaryAsync(row => row.Id, row => (long?)row.Time, token);
            return rows.Select(account => new TimelinePlayer(account, names.GetValueOrDefault(account.Id),
                logins.GetValueOrDefault(account.Id))).ToArray();
        }

        public async Task<TimelinePlayer?> OpponentAsync(long accountId, CancellationToken token)
        {
            var row = await db.Accounts.AsNoTracking().AsSplitQuery().Include(account => account.Characters)
                .Include(account => account.Items).Include(account => account.Progress)
                .SingleOrDefaultAsync(account => account.Id == accountId, token);
            if (row is null) return null;
            var names = await KnownAllianceNamesAsync([accountId], token);
            var lastLogin = await db.Sessions.Where(record => record.AccountId == accountId && record.Generation == row.Generation)
                .MaxAsync(record => (long?)record.CreatedAt, token);
            return new(row, names.GetValueOrDefault(accountId), lastLogin);
        }

        public async Task<long[]> FriendIdsAsync(CancellationToken token)
        {
            var confirmed = db.Friendships.Where(pair => pair.Accepted);
            var first = confirmed.Where(pair => pair.FirstAccountId == session.AccountId &&
                    pair.FirstGeneration == session.Generation &&
                    db.Accounts.Any(account => account.Id == pair.SecondAccountId && account.Generation == pair.SecondGeneration))
                .Select(pair => pair.SecondAccountId);
            var second = confirmed.Where(pair => pair.SecondAccountId == session.AccountId &&
                    pair.SecondGeneration == session.Generation &&
                    db.Accounts.Any(account => account.Id == pair.FirstAccountId && account.Generation == pair.FirstGeneration))
                .Select(pair => pair.FirstAccountId);
            return await first.Union(second).ToArrayAsync(token);
        }

        public async Task<long[]> AllianceIdsAsync(CancellationToken token)
        {
            var alliance = await db.AllianceMemberships.AsNoTracking().Where(member => member.AccountId == session.AccountId &&
                    member.Generation == session.Generation && member.Role != AllianceRole.Applicant)
                .Select(member => (long?)member.AllianceId).SingleOrDefaultAsync(token);
            return alliance is not long allianceId ? [] : await MembersOf(allianceId).ToArrayAsync(token);
        }

        private Task<Dictionary<long, string>> KnownAllianceNamesAsync(long[] ids, CancellationToken token) =>
            (from membership in db.AllianceMemberships
             join alliance in db.Alliances on membership.AllianceId equals alliance.Id
             join account in db.Accounts on new { Id = membership.AccountId, membership.Generation }
                 equals new { account.Id, account.Generation }
             where ids.Contains(account.Id) && alliance.DisbandedAt == null && membership.Role != AllianceRole.Applicant
             select new { account.Id, alliance.Name }).ToDictionaryAsync(row => row.Id, row => row.Name, token);
    }
}
