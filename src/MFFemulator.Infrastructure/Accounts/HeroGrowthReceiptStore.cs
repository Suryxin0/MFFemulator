using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

internal sealed class HeroGrowthReceiptStore(GameDbContext db, AccountSession session) : IHeroGrowthReceiptStore
{
    public Task<HeroGrowthReceipt?> FindAsync(string requestKey, CancellationToken cancellationToken = default) =>
        db.HeroGrowthReceipts.SingleOrDefaultAsync(x => x.AccountId == session.AccountId
            && x.Generation == session.Generation && x.RequestKey == requestKey, cancellationToken);

    public void Add(HeroGrowthReceipt receipt)
    {
        receipt.AccountId = session.AccountId;
        receipt.Generation = session.Generation;
        db.HeroGrowthReceipts.Add(receipt);
    }
}
