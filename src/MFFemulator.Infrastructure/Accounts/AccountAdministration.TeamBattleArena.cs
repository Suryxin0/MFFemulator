using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Characters;
using MFFemulator.Game.TeamBattleArena;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

public sealed partial class AccountAdministration : ITeamBattleArenaAccountStore
{
    public Task<T?> ExecuteTeamBattleArenaAsync<T>(AccountSession session,
        Func<Account, ITeamBattleArenaDirectory, IHeroGrowthReceiptStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken token) where T : class => ExecuteTransactionAsync<T>(session, (account, db, now, cancel) =>
        operation(account, new TeamArenaDirectory(db), new HeroGrowthReceiptStore(db, account.Id, account.Generation), now, cancel), token);

    public async Task<T?> ReadTeamBattleArenaAsync<T>(AccountSession session,
        Func<Account, ITeamBattleArenaDirectory, long, CancellationToken, Task<T?>> operation, CancellationToken token) where T : class
    {
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await db.Sessions.AsNoTracking().AnyAsync(row => row.Token == session.Token &&
                row.AccountId == session.AccountId && row.Generation == session.Generation && row.PacketKey != "", token))
            return null;
        var viewer = await db.Accounts.AsNoTracking().AsSplitQuery().Include(account => account.Progress)
            .SingleOrDefaultAsync(account => account.Id == session.AccountId && account.Generation == session.Generation, token);
        if (viewer is null) return null;
        var result = await operation(viewer, new TeamArenaDirectory(db), clock.GetUtcNow().ToUnixTimeSeconds(), token);
        await transaction.CommitAsync(token);
        return result;
    }

    private sealed class TeamArenaDirectory(GameDbContext db) : ITeamBattleArenaDirectory
    {
        public async Task<TeamBattleArenaPeer[]> PlayersAsync(CancellationToken token)
        {
            var players = await db.Accounts.AsNoTracking().AsSplitQuery()
                .Where(account => account.Progress.Any(progress => progress.Name == TeamBattleArenaLineups.Field))
                .Include(account => account.Progress.Where(row => row.Name == TeamBattleArenaLineups.Field ||
                    row.Name == TeamBattleArenaBattles.ProgressField || row.Name == PlayerProfile.NicknameFragment || row.Name == "accountInfo"))
                .ToArrayAsync(token);
            var allies = await AlliancesAsync(players.Select(row => row.Id).ToArray(), token);
            return players.Select(account => Peer(account, allies.GetValueOrDefault(account.Id))).ToArray();
        }

        public async Task<TeamBattleArenaPeer?> OpponentAsync(long id, int generation, CancellationToken token)
        {
            var player = await db.Accounts.AsNoTracking().AsSplitQuery().Include(account => account.Characters)
                .Include(account => account.Items).Include(account => account.Progress)
                .SingleOrDefaultAsync(account => account.Id == id && account.Generation == generation, token);
            if (player is null) return null;
            return Peer(player, (await AlliancesAsync([id], token)).GetValueOrDefault(id));
        }

        public Task<Account?> DefenderAsync(long id, int generation, CancellationToken token) =>
            db.Accounts.Include(account => account.Progress).SingleOrDefaultAsync(account => account.Id == id &&
                account.Generation == generation, token);

        private Task<Dictionary<long, AllianceView>> AlliancesAsync(long[] ids, CancellationToken token) =>
            (from member in db.AllianceMemberships.AsNoTracking()
             join alliance in db.Alliances on member.AllianceId equals alliance.Id
             join account in db.Accounts on new { Id = member.AccountId, member.Generation }
                 equals new { account.Id, account.Generation }
             where ids.Contains(account.Id) && alliance.DisbandedAt == null && member.Role != AllianceRole.Applicant
             select new { account.Id, Alliance = new AllianceView(alliance.Name, alliance.LevelExperience) })
            .ToDictionaryAsync(row => row.Id, row => row.Alliance, token);

        private static TeamBattleArenaPeer Peer(Account account, AllianceView? alliance) => new(account, alliance?.Name, alliance?.Experience);

        private sealed record AllianceView(string Name, long Experience);
    }
}
