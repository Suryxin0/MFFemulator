using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

internal sealed class HeroGrowthReceiptStore(GameDbContext db, long accountId, int generation) : IHeroGrowthReceiptStore
{
    public Task<HeroGrowthReceipt?> FindAsync(string requestKey, CancellationToken cancellationToken = default) =>
        db.HeroGrowthReceipts.SingleOrDefaultAsync(x => x.AccountId == accountId
            && x.Generation == generation && x.RequestKey == requestKey, cancellationToken);

    public void Add(HeroGrowthReceipt receipt)
    {
        receipt.AccountId = accountId;
        receipt.Generation = generation;
        db.HeroGrowthReceipts.Add(receipt);
    }
}
