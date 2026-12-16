using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;
using MFFemulator.Game.Teams;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MFFemulator.Server.Protocol;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? "http://127.0.0.1:5080");

var dataDirectory = Path.GetFullPath(
    builder.Configuration["MFF:DataDirectory"] ?? "runtime", builder.Environment.ContentRootPath);
Directory.CreateDirectory(dataDirectory);
// Isolated development directories are owned by DevTools. Holding a shared
// lease prevents that tool from restoring a snapshot under a running server.
// Ordinary player directories have no marker and keep the existing behavior.
using var developmentLease = File.Exists(Path.Combine(dataDirectory, "development-scenarios.json"))
    ? new FileStream(Path.Combine(dataDirectory, ".development-tool.lock"), FileMode.OpenOrCreate,
        FileAccess.Read, FileShare.Read) : null;
var templatePath = Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "starter-template.json");
var template = StarterTemplateLoader.Load(templatePath);
builder.Services.AddSingleton(template);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDbContextFactory<GameDbContext>(options => options.UseSqlite(
    new SqliteConnectionStringBuilder
    {
        DataSource = Path.Combine(dataDirectory, "mff.db"), ForeignKeys = true
    }.ToString()));
builder.Services.AddSingleton(service => new AccountAdministration(
    service.GetRequiredService<IDbContextFactory<GameDbContext>>(),
    template, service.GetRequiredService<TimeProvider>(), Path.Combine(dataDirectory, "backups")));
builder.Services.AddSingleton<IAccountAdministration>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IGameAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IStoryAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IHeroGrowthAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IGameMasterStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton(ItemIndexContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "item-index.json.gz")));
builder.Services.AddSingleton<GameMasterService>();
builder.Services.AddSingleton(StoryContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "story-content.json")));
builder.Services.AddSingleton<StoryService>();
builder.Services.AddSingleton(TeamContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "team-response.json")));
builder.Services.AddSingleton<TeamService>();
builder.Services.AddSingleton(SkillContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "skill-content.json")));
builder.Services.AddSingleton<SkillService>();
builder.Services.AddSingleton(HeroGrowthContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "hero-growth-content.json")));
builder.Services.AddSingleton<HeroGrowthService>();
builder.Services.AddSingleton(EquipmentContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "equipment-content.json")));
builder.Services.AddSingleton<EquipmentService>();
builder.Services.AddSingleton<EquipmentResponses>();
builder.Services.AddSingleton(HeroTypeContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "hero-type-content.json")));
builder.Services.AddSingleton<HeroTypeService>();
builder.Services.AddSingleton<HeroTypeResponses>();
builder.Services.AddSingleton(HigherGrowthContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "higher-growth-content.json")));
builder.Services.AddSingleton<HigherGrowthService>();
builder.Services.AddSingleton<HigherGrowthResponses>();
builder.Services.AddSingleton(new HeroGrowthResponses(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "hero-growth-shapes.json")));
builder.Services.AddRazorPages();
builder.Services.AddSingleton<MffPacketCodec>();
builder.Services.AddSingleton(new StartupResponses(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "startup-responses.json")));
builder.Services.AddSingleton<AccountResponses>();

var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<GameDbContext>>().CreateDbContextAsync();
    await using (db)
    {
        await db.Database.MigrateAsync();
        var storyMigration = await StoryRunMigration.MigrateLegacyAsync(db, template, Path.Combine(dataDirectory, "backups"));
        if (storyMigration.Accounts > 0)
            app.Logger.LogInformation("Migrated story storage for {Accounts} accounts, {Runs} runs and {Starts} start receipts; backup retained",
                storyMigration.Accounts, storyMigration.Runs, storyMigration.Starts);
        if (!await db.ServerStates.AnyAsync())
        {
            db.ServerStates.Add(new ServerState());
            await db.SaveChangesAsync();
        }
    }
}

app.UseExceptionHandler("/Error");
app.Use(async (context, next) =>
{
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    await next(context);
    if (context.Request.Path.StartsWithSegments("/NM"))
    {
        app.Logger.LogInformation("Game HTTP {Method} {Path} returned {StatusCode} in {ElapsedMs:F1} ms",
            context.Request.Method, context.Request.Path, context.Response.StatusCode,
            System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
});
app.UseStaticFiles();
app.MapRazorPages();
app.MapGameEndpoints();
app.MapGet("/health", () => Results.Ok(new { status = "running", clientVersion = "12.4.1" }));
app.Run();

public partial class Program;
