using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MFFemulator.Tests;

public sealed class GrowthReceiptMigrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AlreadyAppliedOldMigrationIsNormalizedWithoutDiscardingConflicts(bool injectFailure)
    {
        var path = Path.Combine(Path.GetTempPath(), "mff-receipt-normalization", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            await using var db = new GameDbContext(new DbContextOptionsBuilder<GameDbContext>()
                .UseSqlite($"Data Source={Path.Combine(path, "mff.db")};Pooling=False").Options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261216065510_HeroGrowthReceipts");
            var account = new Account { Label = "legacy", TemplateId = "test", Generation = 2 };
            db.Accounts.Add(account); await db.SaveChangesAsync();
            var json = new JsonObject();
            foreach (var operation in new[] { "equipment", "heroAttribute", "potentialOpen", "potentialEnhance", "potentialLevel", "tier" })
                json[operation] = new JsonObject { ["operation"] = operation, ["unknown"] = null };
            json["conflict"] = new JsonObject { ["operation"] = "tier", ["revision"] = "legacy-copy" };
            json["text"] = "keep me"; json["flag"] = false; json["null"] = null;
            json["future"] = new JsonObject { ["operation"] = "future-operation", ["kept"] = null };
            var original = json.ToJsonString();
            db.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "heroGrowthReceipts", ValueJson = original });
            db.HeroGrowthReceipts.Add(new HeroGrowthReceipt { AccountId = account.Id, Generation = 2,
                RequestKey = "conflict", ValueJson = "{\"operation\":\"tier\",\"revision\":\"authoritative\"}" });
            await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            string backupPath = Path.Combine(path, "backup.db");
            await db.Database.OpenConnectionAsync();
            using (var backup = new SqliteConnection($"Data Source={backupPath};Pooling=False"))
            { backup.Open(); ((SqliteConnection)db.Database.GetDbConnection()).BackupDatabase(backup); }
            if (injectFailure)
            {
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailReceiptCopy BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'migration fault'); END;");
                await Assert.ThrowsAsync<SqliteException>(() => migrator.MigrateAsync());
                Assert.Equal(original, (await db.Progress.AsNoTracking().SingleAsync()).ValueJson);
                Assert.Single(await db.HeroGrowthReceipts.AsNoTracking().ToListAsync());
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailReceiptCopy;");
            }
            await migrator.MigrateAsync(); await migrator.MigrateAsync();
            var leftovers = JsonNode.Parse((await db.Progress.AsNoTracking().SingleAsync()).ValueJson)!.AsObject();
            Assert.Equal(new[] { "conflict", "flag", "future", "null", "text" }, leftovers.Select(x => x.Key).Order());
            Assert.Equal("legacy-copy", (string)leftovers["conflict"]!["revision"]!);
            Assert.Equal(7, await db.HeroGrowthReceipts.CountAsync());
            Assert.Contains(await db.HeroGrowthReceipts.AsNoTracking().ToListAsync(), x => x.RequestKey == "conflict" && x.ValueJson.Contains("authoritative"));
            await using var restored = new GameDbContext(new DbContextOptionsBuilder<GameDbContext>()
                .UseSqlite($"Data Source={backupPath};Pooling=False").Options);
            Assert.Equal(original, (await restored.Progress.SingleAsync()).ValueJson);
            Assert.Single(await restored.HeroGrowthReceipts.ToListAsync());
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(path, true); }
    }
}
