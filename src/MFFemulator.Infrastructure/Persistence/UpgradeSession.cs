using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Persistence;

// One per startup and database. The first actual migration owns the recovery point.
// An unchanged database does not need a fresh copy on every launch.
public sealed class UpgradeSession(GameDbContext db, string backupDirectory)
{
    public string? BackupPath { get; private set; }
    public string Stage { get; set; } = "preflight";

    public static FileStream AcquireWriter(string directory) =>
        new(Path.Combine(directory, ".mff-writer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    internal async Task<string> BeforeWriteAsync(CancellationToken token)
    {
        if (BackupPath is not null) return BackupPath;
        Directory.CreateDirectory(backupDirectory);
        var path = Path.Combine(backupDirectory, $"before-upgrade-{DateTimeOffset.UtcNow:yyyyMMddTHHmmss}-{Guid.NewGuid():N}.db");
        var source = (SqliteConnection)db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(token);
        try
        {
            // Publish only a closed, verified SQLite backup. A failed copy cannot
            // be mistaken for a recovery point after a process interruption.
            await using (var target = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path + ".partial", Pooling = false }.ToString()))
            {
                await target.OpenAsync(token);
                source.BackupDatabase(target);
                await using var check = target.CreateCommand();
                check.CommandText = "PRAGMA quick_check";
                if (await check.ExecuteScalarAsync(token) as string != "ok")
                    throw new InvalidDataException("SQLite upgrade backup failed quick_check.");
            }
            File.Move(path + ".partial", path);
            BackupPath = path;
            return path;
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    public async Task ApplySchemaAsync(CancellationToken token = default)
    {
        Stage = "schema";
        var source = (SqliteConnection)db.Database.GetDbConnection();
        var existing = new FileInfo(source.DataSource) is { Exists: true, Length: > 0 };
        if (existing)
        {
            if (!(await db.Database.GetPendingMigrationsAsync(token)).Any()) return;
            await BeforeWriteAsync(token);
        }
        await db.Database.MigrateAsync(token);
    }

    public async Task EnsureSelectionAsync(CancellationToken token = default)
    {
        Stage = "server-state";
        if (await db.ServerStates.AnyAsync(token)) return;
        if (await db.Accounts.AnyAsync(token)) await BeforeWriteAsync(token);
        db.ServerStates.Add(new ServerState());
        await db.SaveChangesAsync(token);
    }
}
