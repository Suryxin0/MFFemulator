using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Persistence;

public static class UnlimitedStackMigration
{
    public static async Task<string?> MergeLegacyAsync(GameDbContext db, ItemIndexContent index,
        string backupDirectory, CancellationToken cancellationToken = default)
    {
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        if (!File.Exists(connection.DataSource)) return null;
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var schema = connection.CreateCommand();
            schema.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('Items','Progress')";
            if ((long)(await schema.ExecuteScalarAsync(cancellationToken))! != 2) return null;
            var unlimited = index.Items.Where(item => InventoryChanges.IsUnlimitedStack(item.ItemId, item.ItemType, item.MaxStack))
                .Select(item => (item.ItemId, item.ItemType)).ToHashSet();
            var groups = await db.Items.Where(item => item.Quantity > 0)
                .GroupBy(item => new { item.AccountId, item.ItemId, item.ItemType })
                .Where(group => group.Count() > 1).Select(group => group.Key).ToArrayAsync(cancellationToken);
            var candidates = groups.Where(row => unlimited.Contains((row.ItemId, row.ItemType))).ToArray();
            if (candidates.Length == 0) return null;

            var duplicates = new List<AccountItem[]>();
            foreach (var candidate in candidates)
            {
                var rows = await db.Items.Where(item => item.AccountId == candidate.AccountId &&
                        item.ItemId == candidate.ItemId && item.ItemType == candidate.ItemType && item.Quantity > 0)
                    .OrderBy(item => item.InstanceId).ToArrayAsync(cancellationToken);
                var plain = rows.Where(IsPlain).GroupBy(item => item.DetailsJson, StringComparer.Ordinal)
                    .Where(group => group.Count() > 1).Select(group => group.ToArray());
                duplicates.AddRange(plain);
            }
            if (duplicates.Count == 0) return null;

            Directory.CreateDirectory(backupDirectory);
            var path = Path.Combine(backupDirectory, $"before-unlimited-stacks-{Guid.NewGuid():N}.db");
            await using (var backup = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false }.ToString()))
            {
                await backup.OpenAsync(cancellationToken);
                connection.BackupDatabase(backup);
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            foreach (var account in duplicates.GroupBy(rows => rows[0].AccountId))
            {
                var serial = await db.Progress.SingleOrDefaultAsync(row => row.AccountId == account.Key &&
                    row.Name == "inventorySerial", cancellationToken);
                var watermark = serial is null ? new JsonObject() : JsonNode.Parse(serial.ValueJson)!.AsObject();
                watermark["last"] = Math.Max((long?)watermark["last"] ?? 0, account.Max(rows => rows[^1].InstanceId));
                if (serial is null)
                    db.Progress.Add(new AccountProgress { AccountId = account.Key, Name = "inventorySerial",
                        ValueJson = watermark.ToJsonString() });
                else serial.ValueJson = watermark.ToJsonString();

                foreach (var rows in account)
                {
                    rows[0].Quantity = rows.Sum(item => item.Quantity);
                    db.Items.RemoveRange(rows.Skip(1));
                }
            }
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return path;
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static bool IsPlain(AccountItem item) => JsonNode.Parse(item.DetailsJson) is JsonObject value &&
        value.All(field => field.Key switch
        {
            "opt" => field.Value?.ToJsonString() == "\"\"",
            "enPt" or "lockYN" or "wear" or "enLv" => field.Value?.ToJsonString() == "0",
            _ => false,
        });
}
