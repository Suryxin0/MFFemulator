using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Characters;

public interface IHeroGrowthAccountStore : IAccountReceiptStore { }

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
