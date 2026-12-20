using Microsoft.Data.Sqlite;

namespace MFFemulator.Infrastructure.Persistence;

internal static class SqliteBackup
{
    public static async Task PublishAsync(SqliteConnection source, string path, CancellationToken token)
    {
        var partial = path + ".partial";
        await using (var target = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = partial, Pooling = false }.ToString()))
        {
            await target.OpenAsync(token);
            source.BackupDatabase(target);
            await using var check = target.CreateCommand();
            check.CommandText = "PRAGMA quick_check";
            if (await check.ExecuteScalarAsync(token) as string != "ok")
                throw new InvalidDataException("SQLite backup failed quick_check.");
        }
        File.Move(partial, path);
    }
}
