using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Characters;

public interface IHeroGrowthAccountStore
{
    Task<T?> ExecuteGrowthAsync<T>(AccountSession session,
        Func<Account, IHeroGrowthReceiptStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class;
}

public interface IHeroGrowthReceiptStore
{
    Task<HeroGrowthReceipt?> FindAsync(string requestKey, CancellationToken cancellationToken = default);
    void Add(HeroGrowthReceipt receipt);
}

public sealed class HeroGrowthReceipt
{
    public long AccountId { get; set; }
    public int Generation { get; set; }
    public required string RequestKey { get; set; }
    public required string ValueJson { get; set; }
}
