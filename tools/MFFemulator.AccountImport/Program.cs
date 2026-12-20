using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

if (args.Length != 3)
{
    Console.Error.WriteLine("Usage: MFFemulator.AccountImport <template.json> <data-directory> <label>");
    return 2;
}

var template = StarterTemplateLoader.Load(Path.GetFullPath(args[0]));
// Only compare against a shipped directory. Preserve unknown legacy items and report their definition IDs.
var contentRoot = Path.Combine(AppContext.BaseDirectory, "content");
var indexPath = Directory.Exists(contentRoot) ? Directory.EnumerateDirectories(contentRoot)
    .Where(folder => Path.GetFileName(folder) == template.TargetClientVersion)
    .Select(folder => Path.Combine(folder, "item-index.json.gz")).FirstOrDefault(File.Exists) : null;
var catalog = indexPath is null ? null : ItemIndexContent.Load(indexPath);
var unknownDefinitions = catalog?.UnknownDefinitions(template.Items.Select(item => (item.ItemId, item.ItemType)));
var dataDirectory = Path.GetFullPath(args[1]);
Directory.CreateDirectory(dataDirectory);
using var developmentLease = File.Exists(Path.Combine(dataDirectory, "development-scenarios.json"))
    ? new FileStream(Path.Combine(dataDirectory, ".development-tool.lock"), FileMode.OpenOrCreate,
        FileAccess.Read, FileShare.Read) : null;
using var writerLease = UpgradeSession.AcquireWriter(dataDirectory);
var options = new DbContextOptionsBuilder<GameDbContext>().UseSqlite(
    new SqliteConnectionStringBuilder
    {
        DataSource = Path.Combine(dataDirectory, "mff.db"), ForeignKeys = true
    }.ToString()).Options;
var contexts = new ImportContexts(options);
await using (var db = contexts.CreateDbContext())
{
    var backups = Path.Combine(dataDirectory, "backups");
    var upgrade = new UpgradeSession(db, backups);
    try
    {
        await upgrade.ApplySchemaAsync();
        upgrade.Stage = "story-runs";
        await StoryRunMigration.MigrateLegacyAsync(db, backups, upgrade: upgrade);
        await upgrade.EnsureSelectionAsync();
    }
    finally
    {
        Console.Error.WriteLine($"Upgrade stage {upgrade.Stage}, pre-upgrade backup {upgrade.BackupPath ?? "none"}");
    }
}

using var accounts = new AccountAdministration(contexts, template, TimeProvider.System,
    Path.Combine(dataDirectory, "backups"));
var id = await accounts.CreateAsync(args[2]);
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
{
    accountId = id, templateId = template.Id, dataDirectory,
    characters = template.Characters.Count, items = template.Items.Count,
    catalogVersion = catalog?.ClientVersion, unknownDefinitions
}));
return 0;

sealed class ImportContexts(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
{
    public GameDbContext CreateDbContext() => new(options);
}
