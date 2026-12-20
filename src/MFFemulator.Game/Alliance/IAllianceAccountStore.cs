using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Alliance;

public interface IAllianceDirectory
{
    Task<AllianceRecord?> FindAsync(long allianceId, CancellationToken token);
    Task<AllianceRecord[]> ListAsync(string? name, string? country, CancellationToken token);
    Task<AllianceMembership?> MembershipAsync(long accountId, CancellationToken token);
    Task<AllianceMemberView[]> MembersAsync(long allianceId, CancellationToken token);
    Task<AllianceBattleParticipant[]> BattleParticipantsAsync(CancellationToken token);
    Task<AllianceBattleRound[]> WeeklyBattleRoundsAsync(long completedFrom, CancellationToken token);
    Task<StoryRun[]> PendingBattleRewardsAsync(long accountId, int generation, CancellationToken token);
    Task<Dictionary<long, AllianceRecord>> BattleAlliancesAsync(long[] ids, CancellationToken token);
    Task<AllianceBattleWeek?> LastBattleWeekAsync(long before, CancellationToken token);
    Task<Dictionary<long, Account>> BattleRewardAccountsAsync(long[] ids, CancellationToken token);
    Task<AllianceDominationRegistration?> DominationRegistrationAsync(long allianceId, int season, CancellationToken token);
    Task<AllianceDominationRegistration[]> DominationRegistrationsAsync(int season, long closesAt, CancellationToken token);
    Task<AllianceDominationMatch[]> DominationMatchesAsync(int season, CancellationToken token);
    Task<AllianceRecord[]> MatchAlliancesAsync(long[] ids, CancellationToken token);
    Task<AccountProgress[]> SupportStatesAsync(long[] memberIds, CancellationToken token);
    Task<long> NextIdAsync(CancellationToken token);
    void Add(AllianceRecord alliance);
    void Add(AllianceMembership membership);
    void Add(AllianceDominationRegistration registration);
    void Add(AllianceDominationMatch match);
    void Add(AllianceBattleWeek week);
    void Remove(AllianceMembership membership);
}

public interface IAllianceAccountStore
{
    Task<T?> ReadAllianceAsync<T>(AccountSession session,
        Func<Account, IAllianceDirectory, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class;

    Task<T?> ExecuteAllianceAsync<T>(AccountSession session,
        Func<Account, IAllianceDirectory, IHeroGrowthReceiptStore, IStoryRunStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class;
}
