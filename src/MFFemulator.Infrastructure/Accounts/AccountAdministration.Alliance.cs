using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

public sealed partial class AccountAdministration
{
    public async Task<T?> ReadAllianceAsync<T>(AccountSession session,
        Func<Account, IAllianceDirectory, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class
    {
        var account = await LoadGameAccountAsync(session, cancellationToken);
        if (account is null) return null;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await db.Sessions.AnyAsync(row => row.Token == session.Token && row.AccountId == session.AccountId
            && row.Generation == session.Generation, cancellationToken))
            return null;
        var result = await operation(account, new AllianceDirectory(db), clock.GetUtcNow().ToUnixTimeSeconds(),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public Task<T?> ExecuteAllianceAsync<T>(AccountSession session,
        Func<Account, IAllianceDirectory, IHeroGrowthReceiptStore, IStoryRunStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class =>
        ExecuteTransactionAsync<T>(session, (account, db, now, cancel) => operation(account, new AllianceDirectory(db),
            new HeroGrowthReceiptStore(db, account.Id, account.Generation), new StoryRunStore(db, session), now, cancel),
            cancellationToken);

    private sealed class AllianceDirectory(GameDbContext db) : IAllianceDirectory
    {
        public async Task<AllianceRecord?> FindAsync(long allianceId, CancellationToken token)
        {
            var row = await db.Alliances.FindAsync([allianceId], token);
            return row?.DisbandedAt is null ? row : null;
        }

        public Task<AllianceRecord[]> ListAsync(string? name, string? country, CancellationToken token)
        {
            IQueryable<AllianceRecord> rows = db.Alliances.AsNoTracking().Where(row => row.DisbandedAt == null);
            if (name is not null) rows = rows.Where(row => row.Name.ToUpper().Contains(name.ToUpper()));
            if (country is not null) rows = rows.Where(row => row.Country == country);
            return rows.OrderBy(row => row.Id).ToArrayAsync(token);
        }

        public async Task<AllianceMembership?> MembershipAsync(long accountId, CancellationToken token)
        {
            var generation = await db.Accounts.Where(row => row.Id == accountId)
                .Select(row => (int?)row.Generation).SingleOrDefaultAsync(token);
            if (generation is null) return null;
            var member = await db.AllianceMemberships.FindAsync([accountId, generation.Value], token);
            return member is not null && db.Entry(member).State != EntityState.Deleted &&
                await FindAsync(member.AllianceId, token) is not null ? member : null;
        }

        public async Task<AllianceMemberView[]> MembersAsync(long allianceId, CancellationToken token)
        {
            var rows = await (from member in db.AllianceMemberships
                              join account in db.Accounts on new { Id = member.AccountId, member.Generation }
                                  equals new { account.Id, account.Generation }
                              where member.AllianceId == allianceId
                              orderby member.Role, member.JoinedAt, member.AccountId
                              select new AllianceMemberView(member, db.Progress.Where(profile =>
                                  profile.AccountId == member.AccountId && profile.Name == "accountInfo")
                                  .Select(profile => profile.ValueJson).FirstOrDefault(), db.Progress.Where(profile =>
                                  profile.AccountId == member.AccountId && profile.Name == PlayerProfile.NicknameFragment)
                                  .Select(profile => profile.ValueJson).FirstOrDefault(), db.Progress.Where(profile =>
                                  profile.AccountId == member.AccountId && profile.Name == AllianceService.AttendanceFragment)
                                  .Select(profile => profile.ValueJson).FirstOrDefault())).ToListAsync(token);
            rows.RemoveAll(row => db.Entry(row.Membership).State == EntityState.Deleted ||
                row.Membership.AllianceId != allianceId);
            foreach (var added in db.AllianceMemberships.Local.Where(row =>
                         row.AllianceId == allianceId && db.Entry(row).State == EntityState.Added))
            {
                var profile = await db.Progress.AsNoTracking().Where(row => row.AccountId == added.AccountId &&
                        (row.Name == "accountInfo" || row.Name == PlayerProfile.NicknameFragment ||
                            row.Name == AllianceService.AttendanceFragment))
                    .ToDictionaryAsync(row => row.Name, row => row.ValueJson, token);
                rows.Add(new(added, profile.GetValueOrDefault("accountInfo"), profile.GetValueOrDefault(PlayerProfile.NicknameFragment),
                    profile.GetValueOrDefault(AllianceService.AttendanceFragment)));
            }
            return rows.OrderBy(row => row.Membership.Role).ThenBy(row => row.Membership.JoinedAt)
                .ThenBy(row => row.Membership.AccountId).ToArray();
        }

        public async Task<long> NextIdAsync(CancellationToken token) =>
            checked((await db.Alliances.MaxAsync(row => (long?)row.Id, token) ?? 0) + 1);

        public Task<AllianceBattleParticipant[]> BattleParticipantsAsync(CancellationToken token) =>
            (from member in db.AllianceMemberships.AsNoTracking()
             join account in db.Accounts on new { Id = member.AccountId, member.Generation }
                 equals new { account.Id, account.Generation }
             join alliance in db.Alliances on member.AllianceId equals alliance.Id
             join history in db.Progress.Where(row => row.Name == AllianceBattleService.ScoreFragment)
                 on member.AccountId equals history.AccountId
             where member.Role != AllianceRole.Applicant && alliance.DisbandedAt == null
             select new AllianceBattleParticipant(member.AccountId, alliance.Id, alliance.Name, alliance.Emblem,
                 db.Progress.Where(row => row.Name == PlayerProfile.NicknameFragment && row.AccountId == member.AccountId)
                     .Select(row => row.ValueJson).FirstOrDefault(), history.ValueJson)).ToArrayAsync(token);

        public Task<AllianceBattleRound[]> WeeklyBattleRoundsAsync(long completedFrom, CancellationToken token)
        {
            // Completed alliance run records already persist both the played allocation and
            // the timestamp of its result. Filter before bringing JSON into the domain layer.
            var starts = db.StoryRuns.FromSql($"""
                SELECT * FROM StoryRuns
                WHERE json_type(ValueJson, '$.allianceBattleRun') = 'object'
                  AND json_extract(ValueJson, '$.finish.now') >= {completedFrom}
                """).AsNoTracking();
            return (from run in starts
                    join account in db.Accounts.AsNoTracking() on new { Id = run.AccountId, run.Generation }
                        equals new { account.Id, account.Generation }
                    select new AllianceBattleRound(run.AccountId, run.Generation, run.ValueJson,
                        db.Progress.Where(row => row.Name == PlayerProfile.NicknameFragment && row.AccountId == run.AccountId)
                            .Select(row => row.ValueJson).FirstOrDefault())).ToArrayAsync(token);
        }

        public Task<Dictionary<long, AllianceRecord>> BattleAlliancesAsync(long[] ids, CancellationToken token) =>
            db.Alliances.AsNoTracking().Where(row => ids.Contains(row.Id)).ToDictionaryAsync(row => row.Id, token);

        public Task<StoryRun[]> PendingBattleRewardsAsync(long accountId, int generation, CancellationToken token) =>
            db.StoryRuns.Where(run => run.AccountId == accountId && run.Generation == generation &&
                run.ValueJson.Contains("\"earnedPendingRewardDefinitions\":")).ToArrayAsync(token);

        public Task<AllianceBattleWeek?> LastBattleWeekAsync(long before, CancellationToken token) =>
            db.AllianceBattleWeeks.AsNoTracking().Where(row => row.StartedAt < before)
                .OrderByDescending(row => row.StartedAt).FirstOrDefaultAsync(token);

        public Task<Dictionary<long, Account>> BattleRewardAccountsAsync(long[] ids, CancellationToken token) =>
            db.Accounts.Where(row => ids.Contains(row.Id)).Include(row => row.Progress).ToDictionaryAsync(row => row.Id, token);

        public async Task<AllianceDominationRegistration?> DominationRegistrationAsync(long allianceId, int season,
            CancellationToken token) => await db.AllianceDominationRegistrations.FindAsync([season, allianceId], token);

        public Task<AllianceDominationRegistration[]> DominationRegistrationsAsync(int season, long closesAt,
            CancellationToken token) =>
            (from registration in db.AllianceDominationRegistrations
             join alliance in db.Alliances on registration.AllianceId equals alliance.Id
             where registration.Season == season && registration.RegisteredAt < closesAt &&
                 registration.UpdatedAt < closesAt && registration.WithdrawnAt == null && alliance.DisbandedAt == null
             select registration).ToArrayAsync(token);

        public Task<AllianceDominationMatch[]> DominationMatchesAsync(int season, CancellationToken token) =>
            db.AllianceDominationMatches.Where(row => row.Season == season).ToArrayAsync(token);

        public Task<AllianceRecord[]> MatchAlliancesAsync(long[] ids, CancellationToken token) =>
            db.Alliances.Where(row => ids.Contains(row.Id)).ToArrayAsync(token);

        public Task<AccountProgress[]> SupportStatesAsync(long[] memberIds, CancellationToken token) =>
            db.Progress.Where(row => row.Name == AllianceSupportService.Fragment && memberIds.Contains(row.AccountId))
                .ToArrayAsync(token);

        public void Add(AllianceRecord alliance) => db.Alliances.Add(alliance);
        public void Add(AllianceMembership membership) => db.AllianceMemberships.Add(membership);
        public void Add(AllianceDominationRegistration registration) => db.AllianceDominationRegistrations.Add(registration);
        public void Add(AllianceDominationMatch match) => db.AllianceDominationMatches.Add(match);
        public void Add(AllianceBattleWeek week) => db.AllianceBattleWeeks.Add(week);
        public void Remove(AllianceMembership membership) => db.AllianceMemberships.Remove(membership);
    }
}
