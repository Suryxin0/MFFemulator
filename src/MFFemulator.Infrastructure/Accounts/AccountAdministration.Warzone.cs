using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Warzone;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

public sealed partial class AccountAdministration : IWarzoneAccountStore
{
    public Task<T?> ExecuteWarzoneAsync<T>(AccountSession session,
        Func<Account, MFFemulator.Game.Story.IStoryRunStore, MFFemulator.Game.Characters.IHeroGrowthReceiptStore,
            IWarzonePeerStore, long, CancellationToken, Task<T?>> operation, CancellationToken token) where T : class =>
        ExecuteTransactionAsync(session, (account, db, now, ct) => operation(account,
            new StoryRunStore(db, session), new HeroGrowthReceiptStore(db, account.Id, account.Generation),
            new WarzonePeerStore(db), now, ct), token);

    public Task<Account[]?> ReadWarzoneParticipantsAsync(AccountSession session, CancellationToken token) =>
        ReadWarzoneSocialAsync<Account[]>(session, async (db, _, _) => await new WarzonePeerStore(db).WithWarzoneStateAsync(token), token);

    private sealed class WarzonePeerStore(GameDbContext db) : IWarzonePeerStore
    {
        public Task<Account[]> WithWarzoneStateAsync(CancellationToken token) =>
            db.Accounts.AsNoTracking().Where(row => row.Progress.Any(entry => entry.Name == WarzoneService.PlayerField))
                .Include(row => row.Progress.Where(entry => entry.Name == WarzoneService.PlayerField ||
                    entry.Name == WarzoneBattleService.StateField || entry.Name == "accountInfo" || entry.Name == PlayerProfile.NicknameFragment))
                .ToArrayAsync(token);

        public async Task<WarzonePeer?> FindAsync(long id, CancellationToken token)
        {
            var account = await db.Accounts.AsSplitQuery().Include(row => row.Characters).Include(row => row.Items)
                .Include(row => row.Progress).SingleOrDefaultAsync(row => row.Id == id, token);
            return account is null ? null : await WarzonePeerAsync(account, new AllianceDirectory(db), token);
        }
    }

    public Task<WarzonePeer[]?> ReadWarzonePeersAsync(AccountSession session, bool allianceList, CancellationToken token) =>
        ReadWarzoneSocialAsync<WarzonePeer[]>(session, async (db, friends, alliances) =>
        {
            var ids = allianceList ? await WarzoneAllyIdsAsync(alliances, session.AccountId, token) :
                await WarzoneFriendIdsAsync(friends, session.AccountId, token);
            var peers = await db.Accounts.AsNoTracking().Where(account => ids.Contains(account.Id))
                .Include(account => account.Progress.Where(row => row.Name == WarzoneService.PlayerField ||
                    row.Name == "accountInfo" || row.Name == PlayerProfile.NicknameFragment))
                .OrderBy(account => account.Id).ToArrayAsync(token);
            var result = new List<WarzonePeer>();
            foreach (var peer in peers.Where(WarzoneService.HasSavedRoster))
                result.Add(await WarzonePeerAsync(peer, alliances, token));
            return result.ToArray();
        }, token);

    public Task<WarzoneFriendlyMatch?> ReadWarzoneFriendlyMatchAsync(AccountSession session, long targetId, CancellationToken token) =>
        ReadWarzoneSocialAsync<WarzoneFriendlyMatch>(session, async (_, friends, alliances) =>
        {
            if (targetId == session.AccountId) return null;
            if (!(await WarzoneFriendIdsAsync(friends, session.AccountId, token)).Contains(targetId) &&
                !(await WarzoneAllyIdsAsync(alliances, session.AccountId, token)).Contains(targetId)) return null;

            var player = await friends.PublicProfileSourceAsync(session.AccountId, token);
            var opponent = await friends.PublicProfileSourceAsync(targetId, token);
            if (player is null || opponent is null || !WarzoneService.HasSavedRoster(player) ||
                !WarzoneService.HasSavedRoster(opponent)) return null;
            return new(await WarzonePeerAsync(player, alliances, token), await WarzonePeerAsync(opponent, alliances, token));
        }, token);

    public Task<WarzonePeer?> ReadWarzoneOpponentAsync(AccountSession session, long targetId, CancellationToken token) =>
        ReadWarzoneSocialAsync<WarzonePeer>(session, async (_, friends, alliances) =>
        {
            var opponent = await friends.PublicProfileSourceAsync(targetId, token);
            return opponent is not null && WarzoneService.HasSavedRoster(opponent) ?
                await WarzonePeerAsync(opponent, alliances, token) : null;
        }, token);

    private async Task<T?> ReadWarzoneSocialAsync<T>(AccountSession session,
        Func<GameDbContext, FriendshipTransaction, AllianceDirectory, Task<T?>> read, CancellationToken token) where T : class
    {
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var valid = await db.Sessions.Where(row => row.Token == session.Token && row.AccountId == session.AccountId &&
                row.Generation == session.Generation && row.PacketKey != "")
            .AnyAsync(row => db.Accounts.Any(account => account.Id == row.AccountId && account.Generation == row.Generation), token);
        if (!valid) return null;
        var result = await read(db, new FriendshipTransaction(db, session), new AllianceDirectory(db));
        await transaction.CommitAsync(token);
        return result;
    }

    private static async Task<WarzonePeer> WarzonePeerAsync(Account account, AllianceDirectory alliances, CancellationToken token)
    {
        if (await alliances.MembershipAsync(account.Id, token) is { Role: not AllianceRole.Applicant } member &&
            await alliances.FindAsync(member.AllianceId, token) is { } alliance)
            return new(account, alliance.Name, (int)member.Role, alliance.LevelExperience);
        return new(account, null, null, null);
    }

    private static async Task<long[]> WarzoneAllyIdsAsync(AllianceDirectory alliances, long accountId, CancellationToken token)
    {
        if (await alliances.MembershipAsync(accountId, token) is not { Role: not AllianceRole.Applicant } membership) return [];
        return (await alliances.MembersAsync(membership.AllianceId, token))
            .Where(row => row.Membership.AccountId != accountId && row.Membership.Role != AllianceRole.Applicant)
            .Select(row => row.Membership.AccountId).ToArray();
    }

    private static async Task<long[]> WarzoneFriendIdsAsync(FriendshipTransaction friends, long accountId, CancellationToken token) =>
        (await friends.CurrentPairsAsync(token)).Where(row => row.Accepted)
            .Select(row => row.FirstAccountId == accountId ? row.SecondAccountId : row.FirstAccountId).ToArray();
}
