namespace MFFemulator.Game.Accounts;

public sealed record GameMasterItemStack(long InstanceId, int ItemId, int ItemType, long Quantity, string DetailsJson);
public sealed record GameMasterAccountState(long AccountId, string Label, int Generation,
    IReadOnlyDictionary<string, long> Balances, IReadOnlyList<GameMasterItemStack> Items);
public sealed record GameMasterMutation<T>(T Value, string AuditDetails);

public interface IGameMasterStore
{
    Task<GameMasterAccountState?> ReadGameMasterStateAsync(long accountId, CancellationToken cancellationToken = default);
    Task<T> ExecuteManagementAsync<T>(long accountId, string operation,
        Func<Account, long, GameMasterMutation<T>> mutation, CancellationToken cancellationToken = default);
}
