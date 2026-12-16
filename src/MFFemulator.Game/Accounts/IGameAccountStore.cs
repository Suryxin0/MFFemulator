namespace MFFemulator.Game.Accounts;

public interface IGameAccountStore
{
    Task<T?> ExecuteAsync<T>(AccountSession session, Func<Account, long, T?> operation,
        CancellationToken cancellationToken = default) where T : class;
}
