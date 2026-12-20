using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using MFFemulator.Game.Characters;
using MFFemulator.Game.ZombieSurvival;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Persistence;

public sealed partial class GameDbContext(DbContextOptions<GameDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<AccountBalance> Balances => Set<AccountBalance>();
    public DbSet<AccountCharacter> Characters => Set<AccountCharacter>();
    public DbSet<AccountItem> Items => Set<AccountItem>();
    public DbSet<AccountProgress> Progress => Set<AccountProgress>();
    public DbSet<ServerState> ServerStates => Set<ServerState>();
    public DbSet<StoredSession> Sessions => Set<StoredSession>();
    public DbSet<AdministrationEvent> AdministrationEvents => Set<AdministrationEvent>();
    public DbSet<StoryRun> StoryRuns => Set<StoryRun>();
    public DbSet<StoryStartReceipt> StoryStarts => Set<StoryStartReceipt>();
    public DbSet<HeroGrowthReceipt> HeroGrowthReceipts => Set<HeroGrowthReceipt>();
    public DbSet<ZombieStanding> ZombieStandings => Set<ZombieStanding>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        var account = model.Entity<Account>();
        account.HasKey(x => x.Id);
        account.Property(x => x.Label).IsRequired();
        account.HasMany(x => x.Balances).WithOne().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        account.HasMany(x => x.Characters).WithOne().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        account.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        account.HasMany(x => x.Progress).WithOne().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        model.Entity<AccountBalance>().HasKey(x => new { x.AccountId, x.Resource });
        model.Entity<AccountCharacter>().HasKey(x => new { x.AccountId, x.CharacterId });
        model.Entity<AccountItem>().HasKey(x => new { x.AccountId, x.InstanceId });
        model.Entity<AccountProgress>().HasKey(x => new { x.AccountId, x.Name });
        model.Entity<ServerState>().HasKey(x => x.Id);
        model.Entity<ServerState>().HasOne<Account>().WithMany().HasForeignKey(x => x.SelectedAccountId);
        model.Entity<StoredSession>().HasKey(x => x.Token);
        model.Entity<StoredSession>().HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        model.Entity<AdministrationEvent>().HasKey(x => x.Id);
        model.Entity<StoryRun>().HasKey(x => new { x.AccountId, x.Generation, x.GameKey });
        model.Entity<StoryRun>().HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);
        model.Entity<StoryRun>().HasIndex(x => new { x.AccountId, x.Generation, x.StageId });
        model.Entity<StoryStartReceipt>().HasKey(x => new { x.AccountId, x.Generation, x.RequestKey });
        model.Entity<StoryStartReceipt>().HasOne<StoryRun>().WithMany()
            .HasForeignKey(x => new { x.AccountId, x.Generation, x.GameKey }).OnDelete(DeleteBehavior.Cascade);
        model.Entity<HeroGrowthReceipt>().HasKey(x => new { x.AccountId, x.Generation, x.RequestKey });
        model.Entity<HeroGrowthReceipt>().HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);
        // A finished season keeps its entrants and scores if an account is reset later.
        model.Entity<ZombieStanding>().HasKey(x => new { x.Season, x.AccountId, x.Generation });
        model.Entity<ZombieStanding>().HasIndex(x => new { x.AccountId, x.Generation });
        ConfigureAlliance(model);
        ConfigureFriendships(model);
    }
}

public sealed class ServerState
{
    public int Id { get; set; } = 1;
    public long? SelectedAccountId { get; set; }
}

public sealed class StoredSession
{
    public required string Token { get; set; }
    public long AccountId { get; set; }
    public int Generation { get; set; }
    public long CreatedAt { get; set; }
    public string PacketKey { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ApkToken { get; set; } = "";
    public string TicketKey { get; set; } = "";
}

public sealed class AdministrationEvent
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public required string Operation { get; set; }
    public required string Details { get; set; }
    public long CreatedAt { get; set; }
}
