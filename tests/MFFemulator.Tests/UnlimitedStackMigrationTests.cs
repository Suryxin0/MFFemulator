using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Tests;

public sealed class UnlimitedStackMigrationTests
{
    [Fact]
    public async Task LegacyStackMergeBacksUpFirstAndCanRecoverFromAnInterruptedWrite()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-unlimited-stacks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var database = Path.Combine(directory, "mff.db");
        var backups = Path.Combine(directory, "backups");
        try
        {
            await using var db = Open(database);
            await db.Database.MigrateAsync();
            var items = ItemIndexContent.Load(Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "item-index.json.gz"));
            var account = new Account { Label = "stack migration", TemplateId = "isolated" };
            db.Accounts.Add(account);
            await db.SaveChangesAsync();
            db.Items.AddRange(Enumerable.Range(1, 6).Select(serial => new AccountItem
            {
                AccountId = account.Id, InstanceId = serial, ItemId = serial <= 4 ? 10199001 : 115,
                ItemType = serial <= 4 ? 101 : items.Items.Single(row => row.ItemId == 115).ItemType,
                Quantity = serial * 100, DetailsJson = serial == 3 ? "{\"lockYN\":1}" :
                    serial == 4 ? "{\"future\":null}" : "{}",
            }));
            db.HeroGrowthReceipts.Add(new HeroGrowthReceipt
                { AccountId = account.Id, Generation = 0, RequestKey = "old", ValueJson = "{\"isn\":2}" });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var before = await State(db);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail_stack_delete BEFORE DELETE ON Items BEGIN SELECT RAISE(ABORT, 'injected failure'); END;
                """);
            await Assert.ThrowsAsync<DbUpdateException>(() => UnlimitedStackMigration.MergeLegacyAsync(db, items, backups));
            Assert.Equal(before, await State(db));
            await using (var backup = Open(Directory.GetFiles(backups, "*.db").Single()))
                Assert.Equal(before, await State(backup));

            db.ChangeTracker.Clear();
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_stack_delete;");
            using var source = new SqliteConnection($"Data Source={Directory.GetFiles(backups, "*.db").Single()};Pooling=False");
            using var restoredConnection = new SqliteConnection($"Data Source={Path.Combine(directory, "restored.db")};Pooling=False");
            source.Open();
            restoredConnection.Open();
            source.BackupDatabase(restoredConnection);
            await using (var restored = Open(Path.Combine(directory, "restored.db")))
                Assert.Equal(before, await State(restored));

            Assert.NotNull(await UnlimitedStackMigration.MergeLegacyAsync(db, items, backups));
            var after = await State(db);
            Assert.Equal(new long[] { 1, 3, 4, 5, 6 }, after.Select(row => row.Serial));
            Assert.Equal(new long[] { 300, 300, 400, 500, 600 }, after.Select(row => row.Quantity));
            Assert.Equal("{\"isn\":2}", (await db.HeroGrowthReceipts.SingleAsync()).ValueJson);
            await using var restarted = Open(database);
            Assert.Null(await UnlimitedStackMigration.MergeLegacyAsync(restarted, items, backups));
            Assert.Equal(after, await State(restarted));
        }
        finally { Directory.Delete(directory, true); }
    }

    private static GameDbContext Open(string path) => new(new DbContextOptionsBuilder<GameDbContext>()
        .UseSqlite($"Data Source={path};Pooling=False").Options);

    private static async Task<(long Serial, long Quantity, string Details)[]> State(GameDbContext db)
    {
        var rows = await db.Items.AsNoTracking().OrderBy(row => row.InstanceId).ToArrayAsync();
        return rows.Select(row => (row.InstanceId, row.Quantity, row.DetailsJson)).ToArray();
    }
}
