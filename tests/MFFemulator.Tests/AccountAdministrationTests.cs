using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MFFemulator.Tests;

public sealed class AccountAdministrationTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "mff-tests", Guid.NewGuid().ToString("N"));
    private readonly ResetFailureInterceptor failure = new();
    private ContextFactory contexts = null!;
    private AccountAdministration accounts = null!;

    private static AccountTemplate Template => new(
        "test-starter", "12.2.0", "12.4.1", "test-source", "test-only",
        [new("ge", 340), new("gmaxE", 40), new("gcoin", 0)],
        [new(1061000126, 60, 0, "{\"rank\":6}")],
        [new(1, 1000022, 100, 100, "{}")],
        [new("tutorials", "[1,161]")]);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        contexts = new ContextFactory(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={Path.Combine(directory, "mff.db")};Pooling=False;Foreign Keys=True")
            .AddInterceptors(failure).Options);
        await using var db = contexts.CreateDbContext();
        await db.Database.MigrateAsync();
        db.ServerStates.Add(new ServerState());
        await db.SaveChangesAsync();
        accounts = CreateAdministration();
    }

    [Fact]
    public async Task CreationCopiesIndependentStateAndPreservesObservedEnergyOverflow()
    {
        var a = await accounts.CreateAsync(" A ");
        var b = await accounts.CreateAsync("B");
        await using (var db = contexts.CreateDbContext())
        {
            var energy = await db.Balances.SingleAsync(x => x.AccountId == a && x.Resource == "ge");
            energy.Amount = 12;
            await db.SaveChangesAsync();
        }
        await using var stored = contexts.CreateDbContext();
        Assert.Equal(340, (await stored.Balances.SingleAsync(x => x.AccountId == b && x.Resource == "ge")).Amount);
        Assert.Equal(2, await stored.Characters.CountAsync());
        Assert.Equal(2, await stored.Items.CountAsync());
        var summaries = await accounts.ListAsync();
        Assert.Equal("A", summaries[0].Label);
        Assert.True(summaries[0].IsSelected);
        Assert.False(summaries[1].IsSelected);
    }

    [Fact]
    public async Task SwitchingAndReopeningPreserveSelectionAndExistingSessionBinding()
    {
        var a = await accounts.CreateAsync("A");
        var oldSession = await accounts.OpenSelectedSessionAsync();
        var b = await accounts.CreateAsync("B");
        await accounts.RenameAsync(b, "Second");
        await accounts.SelectAsync(b);
        using var reopened = CreateAdministration();
        Assert.Equal(a, (await reopened.ResolveSessionAsync(oldSession.Token))!.AccountId);
        Assert.Equal(b, (await reopened.OpenSelectedSessionAsync()).AccountId);
        Assert.Equal("Second", Assert.Single(await reopened.ListAsync(), x => x.IsSelected).Label);
    }

    [Fact]
    public async Task ResetRebuildsOnlyTargetAndBackupCanRestorePreviousDatabase()
    {
        var a = await accounts.CreateAsync("A");
        var aSession = await accounts.OpenSelectedSessionAsync();
        var b = await accounts.CreateAsync("B");
        await accounts.SelectAsync(b);
        var bSession = await accounts.OpenSelectedSessionAsync();
        await using (var db = contexts.CreateDbContext())
        {
            (await db.Balances.SingleAsync(x => x.AccountId == a && x.Resource == "ge")).Amount = 77;
            (await db.Balances.SingleAsync(x => x.AccountId == b && x.Resource == "ge")).Amount = 88;
            db.Progress.Add(new AccountProgress { AccountId = a, Name = "later", ValueJson = "123" });
            await db.SaveChangesAsync();
        }

        var backup = await accounts.ResetAsync(a);
        Assert.True(File.Exists(backup));
        Assert.Null(await accounts.ResolveSessionAsync(aSession.Token));
        Assert.Equal(bSession, await accounts.ResolveSessionAsync(bSession.Token));
        await using (var db = contexts.CreateDbContext())
        {
            Assert.Equal(340, (await db.Balances.SingleAsync(x => x.AccountId == a && x.Resource == "ge")).Amount);
            Assert.Equal(88, (await db.Balances.SingleAsync(x => x.AccountId == b && x.Resource == "ge")).Amount);
            Assert.False(await db.Progress.AnyAsync(x => x.AccountId == a && x.Name == "later"));
            Assert.Equal(1, (await db.Accounts.SingleAsync(x => x.Id == a)).Generation);
            Assert.Equal(b, (await db.ServerStates.SingleAsync()).SelectedAccountId);
        }

        var restoredPath = Path.Combine(directory, "restored.db");
        File.Copy(backup, restoredPath);
        await using var restored = new GameDbContext(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={restoredPath};Pooling=False").Options);
        await restored.Database.MigrateAsync();
        Assert.Equal(77, (await restored.Balances.SingleAsync(x => x.AccountId == a && x.Resource == "ge")).Amount);
        Assert.True(await restored.Sessions.AnyAsync(x => x.Token == aSession.Token));
        Assert.Equal("ok", await ReadIntegrityAsync(restored));
    }

    [Fact]
    public async Task FailedResetRollsBackDeletedRowsAndSessionAndAllowsRetry()
    {
        var a = await accounts.CreateAsync("A");
        var session = await accounts.OpenSelectedSessionAsync();
        failure.FailReset = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => accounts.ResetAsync(a));
        failure.FailReset = false;
        Assert.Equal(session, await accounts.ResolveSessionAsync(session.Token));
        await using (var db = contexts.CreateDbContext())
        {
            Assert.Equal(0, (await db.Accounts.SingleAsync()).Generation);
            Assert.Equal(3, await db.Balances.CountAsync());
            Assert.Single(await db.Characters.ToListAsync());
            Assert.Single(await db.Items.ToListAsync());
            Assert.False(await db.AdministrationEvents.AnyAsync(x => x.Operation == "reset"));
        }
        await accounts.ResetAsync(a);
        Assert.Null(await accounts.ResolveSessionAsync(session.Token));
    }

    [Fact]
    public async Task FailedBackupLeavesAccountUntouched()
    {
        var a = await accounts.CreateAsync("A");
        var blockedPath = Path.Combine(directory, "file-as-directory");
        await File.WriteAllTextAsync(blockedPath, "occupied");
        using var broken = new AccountAdministration(contexts, Template, TimeProvider.System, blockedPath);
        await Assert.ThrowsAsync<IOException>(() => broken.ResetAsync(a));
        Assert.Equal(0, Assert.Single(await accounts.ListAsync()).Generation);
    }

    [Fact]
    public async Task ConcurrentCreatesAndSelectionsKeepOnePersistedSelection()
    {
        var ids = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => accounts.CreateAsync($"Account {i}")));
        Assert.Equal(12, ids.Distinct().Count());
        await Task.WhenAll(ids.Select(id => accounts.SelectAsync(id)));
        Assert.Single(await accounts.ListAsync(), x => x.IsSelected);
        await using var db = contexts.CreateDbContext();
        Assert.Equal(12, await db.Characters.CountAsync());
        Assert.Equal(24, await db.AdministrationEvents.CountAsync());
    }

    [Fact]
    public async Task EmptySelectionUnknownAccountAndInvalidLabelsHaveNoSideEffects()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => accounts.OpenSelectedSessionAsync());
        await Assert.ThrowsAsync<KeyNotFoundException>(() => accounts.SelectAsync(999));
        await Assert.ThrowsAsync<ArgumentException>(() => accounts.CreateAsync("  "));
        await Assert.ThrowsAsync<ArgumentException>(() => accounts.CreateAsync("bad\nlabel"));
        Assert.Empty(await accounts.ListAsync());
    }

    private AccountAdministration CreateAdministration() =>
        new(contexts, Template, TimeProvider.System, Path.Combine(directory, "backups"));

    private static async Task<string?> ReadIntegrityAsync(GameDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        return (string?)await command.ExecuteScalarAsync();
    }

    public Task DisposeAsync()
    {
        accounts.Dispose();
        Directory.Delete(directory, recursive: true);
        return Task.CompletedTask;
    }

    private sealed class ContextFactory(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
    {
        public GameDbContext CreateDbContext() => new(options);
    }

    private sealed class ResetFailureInterceptor : SaveChangesInterceptor
    {
        public bool FailReset { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (FailReset && eventData.Context!.ChangeTracker.Entries<AdministrationEvent>()
                .Any(x => x.Entity.Operation == "reset"))
            {
                throw new InvalidOperationException("Injected failure after old rows were deleted.");
            }
            return ValueTask.FromResult(result);
        }
    }
}
