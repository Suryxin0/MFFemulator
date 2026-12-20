using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.TeamBattleArena;

public sealed record TeamBattleArenaPeer(Account Account, string? AllianceName, long? AllianceExperience);

public interface ITeamBattleArenaDirectory
{
    Task<TeamBattleArenaPeer[]> PlayersAsync(CancellationToken token);
    Task<TeamBattleArenaPeer?> OpponentAsync(long id, int generation, CancellationToken token);
    Task<Account?> DefenderAsync(long id, int generation, CancellationToken token);
}

public interface ITeamBattleArenaAccountStore
{
    Task<T?> ReadTeamBattleArenaAsync<T>(AccountSession session,
        Func<Account, ITeamBattleArenaDirectory, long, CancellationToken, Task<T?>> operation, CancellationToken token) where T : class;

    Task<T?> ExecuteTeamBattleArenaAsync<T>(AccountSession session,
        Func<Account, ITeamBattleArenaDirectory, IHeroGrowthReceiptStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken token) where T : class;
}
