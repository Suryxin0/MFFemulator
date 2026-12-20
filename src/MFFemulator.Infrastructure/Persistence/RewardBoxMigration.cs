using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Persistence;

public static class RewardBoxMigration
{
    public static async Task<string?> MoveLegacyBoxesAsync(GameDbContext db, MailboxService mailbox,
        IReadOnlyDictionary<int, BoxRecoveryDelivery> sources, long now, string backupDirectory,
        CancellationToken cancellationToken = default)
    {
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        if (!File.Exists(connection.DataSource)) return null;
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var schema = connection.CreateCommand();
            schema.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('Accounts','Items','Progress')";
            if ((long)(await schema.ExecuteScalarAsync(cancellationToken))! != 3) return null;

            var pools = sources.Keys.ToArray();
            var inventoryOwners = db.Items.Where(item => item.ItemType == 300 && pools.Contains(item.ItemId) && item.Quantity > 0)
                .Select(item => item.AccountId);
            var mailOwners = db.Progress.Where(progress => progress.Name == "mailboxMessages").Select(progress => progress.AccountId);
            var owners = inventoryOwners.Union(mailOwners);
            var accounts = await db.Accounts.Where(account => owners.Contains(account.Id))
                .Include(account => account.Items.Where(item => item.ItemType == 300 && pools.Contains(item.ItemId) && item.Quantity > 0))
                .Include(account => account.Progress.Where(progress =>
                    progress.Name == "mailboxMessages" || progress.Name == "mailboxSequence" || progress.Name == "inventorySerial"))
                .AsSplitQuery().ToArrayAsync(cancellationToken);
            var recovered = 0;
            foreach (var account in accounts)
                recovered = checked(recovered + mailbox.RecoverLegacyRandomBoxes(account, sources, now));
            if (recovered == 0) return null;

            Directory.CreateDirectory(backupDirectory);
            var path = Path.Combine(backupDirectory, $"before-reward-boxes-{Guid.NewGuid():N}.db");
            await using (var backup = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false }.ToString()))
            {
                await backup.OpenAsync(cancellationToken);
                connection.BackupDatabase(backup);
            }
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return path;
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Database.CloseConnectionAsync();
        }
    }
}
