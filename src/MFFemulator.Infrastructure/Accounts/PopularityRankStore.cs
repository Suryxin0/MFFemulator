using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

public sealed class PopularityRankStore(IDbContextFactory<GameDbContext> contexts, PopularityRanking ranking)
{
    public async Task<PopularityRow[]?> ReadAsync(AccountSession session, PopularityKind kind, int filter, long dayStart,
        CancellationToken token)
    {
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await db.Accounts.AnyAsync(account => account.Id == session.AccountId && account.Generation == session.Generation
            && db.Sessions.Any(row => row.AccountId == account.Id && row.Generation == account.Generation
                && row.Token == session.Token && row.PacketKey != ""), token))
            return null;

        var receipts = from receipt in db.HeroGrowthReceipts.AsNoTracking()
                       join account in db.Accounts on new { Id = receipt.AccountId, receipt.Generation }
                           equals new { account.Id, account.Generation }
                       select receipt;
        var rows = kind switch
        {
            PopularityKind.RecentHero => ranking.RankRecentHeroes(filter, dayStart,
                await db.Progress.AsNoTracking().Where(row => row.Name == PopularityRanking.HeroThresholdFragment)
                    .ToArrayAsync(token),
                await ReadReceiptsAsync(receipts.Where(row => row.RequestKey.StartsWith(PopularityRanking.TierReceipt)
                    || row.RequestKey.StartsWith(PopularityRanking.TranscendReceipt)), token)),
            PopularityKind.OverallHero => ranking.RankOverallHeroes(filter, await db.Characters.AsNoTracking().ToArrayAsync(token)),
            PopularityKind.UniformPurchase => ranking.RankUniforms(true, dayStart,
                await ReadReceiptsAsync(receipts.Where(row => row.RequestKey.StartsWith(PopularityRanking.PurchaseReceipt)), token)),
            PopularityKind.UniformUpgrade => ranking.RankUniforms(false, dayStart,
                await ReadReceiptsAsync(receipts.Where(row => row.RequestKey.StartsWith(PopularityRanking.UpgradeReceipt)
                    || row.RequestKey.StartsWith(PopularityRanking.UniformItemReceipt)), token)),
            PopularityKind.ComicCard => ranking.RankCards(filter == 2, await db.Accounts.AsNoTracking().AsSplitQuery()
                .Include(account => account.Progress.Where(row => row.Name == PopularityRanking.CardAccountFragment))
                .Include(account => account.Items.Where(item => item.ItemType == ComicCardService.ItemType && item.Quantity == 1))
                .ToArrayAsync(token)),
            PopularityKind.CustomGear => ranking.RankCustomGear(filter,
                await db.Accounts.AsNoTracking().Include(account => account.Characters).ToArrayAsync(token)),
            PopularityKind.Iso8 => ranking.RankIso8(filter, await db.Accounts.AsNoTracking().AsSplitQuery()
                .Include(account => account.Characters)
                .Include(account => account.Items.Where(item => item.ItemType >= 200 && item.ItemType <= 207 && item.Quantity == 1))
                .ToArrayAsync(token)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        await transaction.CommitAsync(token);
        return rows;
    }

    private static Task<PopularityReceipt[]> ReadReceiptsAsync(IQueryable<HeroGrowthReceipt> rows, CancellationToken token) =>
        rows.Select(row => new PopularityReceipt(row.AccountId, row.RequestKey, row.ValueJson)).ToArrayAsync(token);
}
