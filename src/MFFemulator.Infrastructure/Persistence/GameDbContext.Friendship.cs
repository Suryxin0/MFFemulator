using MFFemulator.Game.Accounts;
using MFFemulator.Game.Social;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Persistence;

public sealed partial class GameDbContext
{
    public DbSet<Friendship> Friendships => Set<Friendship>();
    public DbSet<FriendPointGift> FriendPointGifts => Set<FriendPointGift>();

    private static void ConfigureFriendships(ModelBuilder model)
    {
        var pairs = model.Entity<Friendship>();
        pairs.HasKey(row => new { row.FirstAccountId, row.FirstGeneration, row.SecondAccountId, row.SecondGeneration });
        pairs.HasIndex(row => new { row.SecondAccountId, row.SecondGeneration });
        pairs.HasOne<Account>().WithMany().HasForeignKey(row => row.FirstAccountId).OnDelete(DeleteBehavior.Cascade);
        pairs.HasOne<Account>().WithMany().HasForeignKey(row => row.SecondAccountId).OnDelete(DeleteBehavior.Cascade);
        var gifts = model.Entity<FriendPointGift>();
        gifts.HasKey(row => new { row.SenderId, row.SenderGeneration, row.RecipientId, row.RecipientGeneration, row.DayEnding });
        gifts.HasIndex(row => new { row.RecipientId, row.RecipientGeneration });
        gifts.HasOne<Account>().WithMany().HasForeignKey(row => row.SenderId).OnDelete(DeleteBehavior.Cascade);
        gifts.HasOne<Account>().WithMany().HasForeignKey(row => row.RecipientId).OnDelete(DeleteBehavior.Cascade);
    }
}
