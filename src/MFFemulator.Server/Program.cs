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
using System.Text.Json;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? "http://127.0.0.1:5080");

var bundleEachDirectory = builder.Configuration["MFF:BundleEachDirectory"];
var bundleEachManifestPath = builder.Configuration["MFF:BundleEachManifest"];
var bundleEachManifest = LoadBundleEachManifest(bundleEachDirectory, bundleEachManifestPath);

var dataDirectory = Path.GetFullPath(
    builder.Configuration["MFF:DataDirectory"] ?? "runtime", builder.Environment.ContentRootPath);
Directory.CreateDirectory(dataDirectory);
// Isolated development directories are owned by DevTools. Holding a shared
// lease prevents that tool from restoring a snapshot under a running server.
// Ordinary player directories have no marker and keep the existing behavior.
using var developmentLease = File.Exists(Path.Combine(dataDirectory, "development-scenarios.json"))
    ? new FileStream(Path.Combine(dataDirectory, ".development-tool.lock"), FileMode.OpenOrCreate,
        FileAccess.Read, FileShare.Read) : null;
var contentDirectory = Path.Combine(AppContext.BaseDirectory, "content", "12.4.1");
var templatePath = Path.Combine(contentDirectory, "starter-template.json");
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
    template, service.GetRequiredService<TimeProvider>(), Path.Combine(dataDirectory, "backups"),
    service.GetRequiredService<EpicQuestActivities>()));
builder.Services.AddSingleton<IAccountAdministration>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IGameAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IStoryAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IHeroGrowthAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IGameMasterStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton(ItemIndexContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "item-index.json.gz")));
builder.Services.AddSingleton(services =>
{
    var items = services.GetRequiredService<ItemIndexContent>();
    var packages = ItemPackageContent.Load(Path.Combine(contentDirectory, "point-shop-content.json.gz"), items);
    var war = services.GetRequiredService<WarContent>();
    var draws = packages.Draws.ToDictionary(entry => entry.Key, entry => entry.Value);
    foreach (var (pool, rewards) in war.StoryBoxDraws.Concat(war.LocalItemDraws(items)))
        if (!draws.TryAdd(pool, rewards))
            throw new InvalidDataException($"Story-box pool {pool} collides with an existing item package.");
    var heroChoices = packages.ShopHeroChoices.Concat(war.EpicStarterChoices).ToDictionary();
    var boxDelivery = war.StoryBoxDraws.Keys.ToDictionary(pool => pool, _ => new BoxRecoveryDelivery(1, DeliverContents: true));
    foreach (var upgrade in war.DispatchLevels.Values.Select(level => level.Reward).Where(reward => reward.Type == 300)
        .Select(reward => reward.Value).Distinct())
        boxDelivery.Add(upgrade, new BoxRecoveryDelivery(DispatchService.UpgradeMailSource));
    if (boxDelivery.Keys.Any(pool => !draws.ContainsKey(pool)))
        throw new InvalidDataException("A non-inventory reward has no random pool.");
    return packages with { Draws = draws, ShopHeroChoices = heroChoices, NonInventoryDraws = boxDelivery };
});
builder.Services.AddSingleton<GameMasterService>();
builder.Services.AddSingleton(StoryContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "story-content.json")));
builder.Services.AddSingleton<StoryService>();
builder.Services.AddSingleton<StoryPiecesService>();
builder.Services.AddSingleton(TeamContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "team-response.json")));
builder.Services.AddSingleton<TeamService>();
builder.Services.AddSingleton(services =>
{
    var items = services.GetRequiredService<ItemIndexContent>();
    return TeamRosterRules.Load(Path.Combine(contentDirectory, "team-rules.json"),
        items.ClientVersion, items.Source.BundleSha256);
});
builder.Services.AddSingleton<TeamRosterService>();
builder.Services.AddSingleton(SkillContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "skill-content.json")));
builder.Services.AddSingleton<SkillService>();
builder.Services.AddSingleton(HeroGrowthContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "hero-growth-content.json")));
builder.Services.AddSingleton<HeroGrowthService>();
builder.Services.AddSingleton(EquipmentContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "equipment-content.json")));
builder.Services.AddSingleton<EquipmentService>();
builder.Services.AddSingleton(services => UruContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "uru-content.json"),
    services.GetRequiredService<EquipmentContent>(), services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton<UruService>();
builder.Services.AddSingleton(services => ArtifactContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "artifact-content.json"),
    services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton(services => ArtifactPrimaryWeights.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "artifact-primary-weights.json"),
    services.GetRequiredService<ArtifactContent>()));
builder.Services.AddSingleton<ArtifactService>();
builder.Services.AddSingleton(services => SpecialEquipmentContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "special-equipment-content.json"),
    services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton<SpecialEquipmentService>();
builder.Services.AddSingleton(services => ComicCardContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "comic-card-content.json.gz"),
    services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton(services => ComicCardProbabilities.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "official-probability-catalog.json.gz"),
    services.GetRequiredService<ComicCardContent>()));
builder.Services.AddSingleton<ComicCardService>();
builder.Services.AddSingleton(services => SwordContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "sword-content.json"),
    services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton<SwordService>();
builder.Services.AddSingleton(services => JarvisContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "jarvis-content.json.gz"),
    services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton<JarvisService>();
builder.Services.AddSingleton(services => EmblemContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "emblem-content.json.gz"),
    services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton<RewardInventory>();
builder.Services.AddSingleton<EmblemService>();
builder.Services.AddSingleton(services => MailboxContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "mailbox-content.json.gz"),
    services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton<MailboxService>();
builder.Services.AddSingleton<MailboxResponses>();
builder.Services.AddSingleton(services => AgentContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "agent-content.json.gz"),
    services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton<AgentService>();
builder.Services.AddSingleton(services => UruComposeContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "uru-compose-weights.json"),
    services.GetRequiredService<UruContent>()));
builder.Services.AddSingleton<EquipmentResponses>();
builder.Services.AddSingleton(HeroTypeContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "hero-type-content.json")));
builder.Services.AddSingleton<HeroTypeService>();
builder.Services.AddSingleton<HeroTypeResponses>();
builder.Services.AddSingleton(HigherGrowthContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "higher-growth-content.json")));
builder.Services.AddSingleton<HigherGrowthService>();
builder.Services.AddSingleton(services => HeroClosureContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "hero-closure-content.json"),
    services.GetRequiredService<HigherGrowthContent>()));
builder.Services.AddSingleton<HeroAwakeningService>();
builder.Services.AddSingleton<PotentialTicketService>();
builder.Services.AddSingleton<HeroPromotionTicketService>();
builder.Services.AddSingleton(services => UniformContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "uniform-content.json"),
    services.GetRequiredService<HigherGrowthContent>()));
builder.Services.AddSingleton(services => UniformShopContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "uniform-shop.json"),
    services.GetRequiredService<UniformContent>()));
builder.Services.AddSingleton<UniformService>();
builder.Services.AddSingleton(services => ShopCatalog.Load(
    Path.Combine(contentDirectory, "shop-content.json.gz"),
    Path.Combine(contentDirectory, "shop-emblem-weights.json"),
    services.GetRequiredService<UniformShopContent>(), services.GetRequiredService<ItemIndexContent>(),
    services.GetRequiredService<RewardInventory>(), services.GetRequiredService<EmblemContent>(),
    services.GetRequiredService<ShopRedemptionContent>()));
builder.Services.AddSingleton(services => new ShopService(services.GetRequiredService<IHeroGrowthAccountStore>(),
    services.GetRequiredService<ShopCatalog>().Offers, services.GetRequiredService<ItemIndexContent>(),
    services.GetRequiredService<RewardInventory>(), services.GetRequiredService<EmblemService>(),
    services.GetRequiredService<ShopRedemptionContent>().Offers, services.GetRequiredService<ShopRedemptionContent>().Progress,
    services.GetRequiredService<MailboxService>()));
builder.Services.AddSingleton<ShopResponses>();
builder.Services.AddSingleton(services => ShopRedemptionContent.Load(
    Path.Combine(contentDirectory, "point-shop-content.json.gz"),
    services.GetRequiredService<UniformShopContent>(),
    services.GetRequiredService<ItemIndexContent>(), services.GetRequiredService<ItemPackageContent>(),
    services.GetRequiredService<RewardInventory>(), services.GetRequiredService<MailboxService>()));
builder.Services.AddSingleton(services => SquadContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "squad-content.json"),
    services.GetRequiredService<HigherGrowthContent>(), services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton<SquadService>();
builder.Services.AddSingleton(services =>
{
    var items = services.GetRequiredService<ItemIndexContent>();
    return TutorialContent.Load(Path.Combine(contentDirectory, "tutorial-content.json"),
        items.ClientVersion, items.Source.BundleSha256);
});
builder.Services.AddSingleton<AccountGuideService>();
builder.Services.AddSingleton(services => CraftingContent.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "crafting-content.json"),
    services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton<CraftingService>();
builder.Services.AddSingleton<CraftingHeroRewards>();
builder.Services.AddSingleton<CraftingRequests>();
builder.Services.AddSingleton<ItemPackageService>();
builder.Services.AddSingleton<ItemUseDispatcher>();
builder.Services.AddSingleton<SharedInventoryDispatcher>();
builder.Services.AddSingleton<HigherGrowthResponses>();
builder.Services.AddSingleton(Iso8Content.Load(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "iso8-content.json")));
builder.Services.AddSingleton<Iso8Service>();
builder.Services.AddSingleton(new HeroGrowthResponses(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "hero-growth-shapes.json")));
builder.Services.AddRazorPages();
builder.Services.AddSingleton<MffPacketCodec>();
builder.Services.AddSingleton(new StartupResponses(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "startup-responses.json")));
builder.Services.AddSingleton(services => new PowerSavingThemeService(services.GetRequiredService<IHeroGrowthAccountStore>(),
    services.GetRequiredService<ItemIndexContent>(),
    (int)services.GetRequiredService<StartupResponses>().Copy("Login2", 0)["desc"]!["currThemeID"]!));
builder.Services.AddSingleton(services =>
{
    var items = services.GetRequiredService<ItemIndexContent>();
    return WarContent.Load(Path.Combine(contentDirectory, "war-content.json.gz"), items.ClientVersion, items.Source.BundleSha256);
});
builder.Services.AddSingleton(services => new WarMissionService(services.GetRequiredService<IHeroGrowthAccountStore>(),
    services.GetRequiredService<WarContent>(), services.GetRequiredService<RewardInventory>(),
    services.GetRequiredService<MailboxService>(),
    services.GetRequiredService<StartupResponses>().Copy("Login", 0)["desc"]!["fInfo"]!.AsObject()));
builder.Services.AddSingleton(services => new DynamicStoryService(services.GetRequiredService<IHeroGrowthAccountStore>(),
    services.GetRequiredService<WarContent>(), services.GetRequiredService<WarMissionService>(),
    services.GetRequiredService<EmblemService>(),
    services.GetRequiredService<StartupResponses>().Copy("Login", 0)["desc"]!["dynamicStoryInfo"]!.AsObject(),
    services.GetRequiredService<ItemPackageContent>(), services.GetRequiredService<MailboxService>()));
builder.Services.AddSingleton<WarBattleService>();
builder.Services.AddSingleton<HiddenStoryService>();
builder.Services.AddSingleton<DispatchService>();
builder.Services.AddSingleton<DispatchStoreService>();
builder.Services.AddSingleton<EpicQuestService>();
builder.Services.AddSingleton<EpicQuestActivities>();
builder.Services.AddSingleton<WarResponses>();
builder.Services.AddSingleton(services => new Iso8PopularRankResponses(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "iso8-popular-rank.json"),
    services.GetRequiredService<StartupResponses>()));
builder.Services.AddSingleton<AccountResponses>();

var app = builder.Build();
// Resolve the new content before opening or migrating an account database.
_ = app.Services.GetRequiredService<ShopResponses>();
_ = app.Services.GetRequiredService<WarResponses>();
app.Services.GetRequiredService<DynamicStoryService>().ValidateRewards();
_ = app.Services.GetRequiredService<TutorialContent>();
_ = app.Services.GetRequiredService<TeamRosterRules>();
// Release only after the host has drained and stopped serving requests.
// The outer using still disposes the lease if startup fails.
if (developmentLease is not null)
    app.Lifetime.ApplicationStopped.Register(developmentLease.Dispose);
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<GameDbContext>>().CreateDbContextAsync();
    await using (db)
    {
        var mailBackup = await RewardBoxMigration.MoveLegacyBoxesAsync(db,
            scope.ServiceProvider.GetRequiredService<MailboxService>(),
            scope.ServiceProvider.GetRequiredService<ItemPackageContent>().NonInventoryDraws,
            scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().ToUnixTimeSeconds(),
            Path.Combine(dataDirectory, "backups"));
        if (mailBackup is not null)
            app.Logger.LogInformation("Recovered legacy non-inventory reward boxes; backup retained");
        var stacksBackup = await UnlimitedStackMigration.MergeLegacyAsync(db,
            scope.ServiceProvider.GetRequiredService<ItemIndexContent>(), Path.Combine(dataDirectory, "backups"));
        if (stacksBackup is not null)
            app.Logger.LogInformation("Consolidated legacy unlimited stacks; backup retained");
        await db.Database.MigrateAsync();
        var storyMigration = await StoryRunMigration.MigrateLegacyAsync(db, Path.Combine(dataDirectory, "backups"));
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
app.MapGet("/BundleEach/{file}", (HttpContext context, string file) => ServeBundleEach(context, file, bundleEachManifest));
app.MapGet("/mheroesgb/DIST/Android/{clientHash}/BundleEach/{file}",
    (HttpContext context, string clientHash, string file) => ServeBundleEach(context, file, bundleEachManifest, clientHash));
app.MapGet("/health", () => Results.Ok(new { status = "running", clientVersion = "12.4.1" }));
app.Run();

static IReadOnlyDictionary<string, string> LoadBundleEachManifest(string? directory, string? manifestPath)
{
    if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(manifestPath)
        || !Directory.Exists(directory) || !File.Exists(manifestPath))
        return new Dictionary<string, string>(StringComparer.Ordinal);
    var root = Path.GetFullPath(directory);
    var input = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(manifestPath))
        ?? throw new InvalidDataException("BundleEach manifest is not a JSON object.");
    var result = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var pair in input)
    {
        if (!Regex.IsMatch(pair.Key, "\\A[0-9A-F]{32}\\.zip\\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException($"Invalid BundleEach resource key: {pair.Key}");
        var candidate = Path.GetFullPath(Path.Combine(root, pair.Value));
        if (!candidate.StartsWith(root + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || !File.Exists(candidate))
            throw new InvalidDataException($"BundleEach resource is missing or outside its root: {pair.Key}");
        result[pair.Key] = candidate;
    }
    return result;
}

static IResult ServeBundleEach(HttpContext context, string file, IReadOnlyDictionary<string, string> manifest,
    string? clientHash = null)
{
    context.Response.Headers.CacheControl = "no-store";
    if ((clientHash is not null && !Regex.IsMatch(clientHash, "\\A[0-9a-f]{32}\\z", RegexOptions.CultureInvariant))
        || !Regex.IsMatch(file, "\\A[0-9A-F]{32}\\.zip\\z", RegexOptions.CultureInvariant)
        || !manifest.TryGetValue(file, out var path) || !File.Exists(path))
    {
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("MFFemulator.BundleEach")
            .LogWarning("BundleEach resource unavailable: {File}", file);
        return Results.NotFound();
    }
    context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
    return Results.File(path, "application/zip", enableRangeProcessing: false);
}

public partial class Program;
