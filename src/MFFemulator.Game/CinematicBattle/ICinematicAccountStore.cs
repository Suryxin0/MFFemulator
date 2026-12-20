using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.CinematicBattle;

public interface ICinematicAccountStore
{
    Task<T?> ExecuteCinematicAsync<T>(AccountSession session,
        Func<Account, IStoryRunStore, ICinematicStandings, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class;
}

public interface ICinematicStandings
{
    Task<CinematicStandingSource[]> ReadOthersAsync(CancellationToken cancellationToken);
}

public sealed record CinematicStandingSource(long AccountId, string ScoresJson, string? ProfileJson, string? NicknameJson = null);
