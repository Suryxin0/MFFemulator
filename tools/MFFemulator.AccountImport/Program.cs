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
var dataDirectory = Path.GetFullPath(args[1]);
Directory.CreateDirectory(dataDirectory);
var options = new DbContextOptionsBuilder<GameDbContext>().UseSqlite(
    new SqliteConnectionStringBuilder
    {
        DataSource = Path.Combine(dataDirectory, "mff.db"), ForeignKeys = true
    }.ToString()).Options;
var contexts = new ImportContexts(options);
await using (var db = contexts.CreateDbContext())
{
    await db.Database.MigrateAsync();
    await StoryRunMigration.MigrateLegacyAsync(db, template, Path.Combine(dataDirectory, "backups"));
    if (!await db.ServerStates.AnyAsync())
    {
        db.ServerStates.Add(new ServerState());
        await db.SaveChangesAsync();
    }
}

using var accounts = new AccountAdministration(contexts, template, TimeProvider.System,
    Path.Combine(dataDirectory, "backups"));
var id = await accounts.CreateAsync(args[2]);
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
{
    accountId = id, templateId = template.Id, dataDirectory,
    characters = template.Characters.Count, items = template.Items.Count
}));
return 0;

sealed class ImportContexts(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
{
    public GameDbContext CreateDbContext() => new(options);
}
