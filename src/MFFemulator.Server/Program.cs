using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;
using MFFemulator.Game.Teams;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Rift;
using MFFemulator.Game.WorldBoss;
using MFFemulator.Game.GiantBoss;
using MFFemulator.Game.Shadowland;
using MFFemulator.Game.ZombieSurvival;
using MFFemulator.Game.CinematicBattle;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Social;
using MFFemulator.Game.TeamBattleArena;
using MFFemulator.Game.Timeline;
using MFFemulator.Game.Warzone;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MFFemulator.Server.Protocol;
using MFFemulator.Server.Protocol.Alliance;
using MFFemulator.Server.Protocol.TeamBattleArena;
using MFFemulator.Server.Protocol.Timeline;
using MFFemulator.Server.Protocol.Warzone;
using MFFemulator.Server.Protocol.WorldBoss;
using MFFemulator.Server.Catalog;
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
using var writerLease = UpgradeSession.AcquireWriter(dataDirectory);
const string clientVersion = "12.4.1";
var contentDirectory = Path.Combine(AppContext.BaseDirectory, "content", clientVersion);
var templatePath = Path.Combine(contentDirectory, "starter-template.json");
var template = StarterTemplateLoader.Load(templatePath);
if (template.TargetClientVersion != clientVersion)
    throw new InvalidDataException($"{templatePath}: targetClientVersion expected {clientVersion}.");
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
    service.GetRequiredService<EpicQuestActivities>(), service.GetRequiredService<WarContent>().Burning.Recovery,
    service.GetRequiredService<DailyAchievementContent>(), service.GetRequiredService<PopularityRanking>(),
    service.GetRequiredService<AchievementContent>(), service.GetRequiredService<GuidedTaskContent>(),
    service.GetRequiredService<PassContent>(), service.GetRequiredService<TimedActivityContent>()));
builder.Services.AddSingleton<IAccountAdministration>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IGameAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IStoryAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IAccountReceiptStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IHeroGrowthAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IGameMasterStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IZombieAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<ICinematicAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IAllianceAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<IFriendshipStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<ITimelineAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<PlayerProfileService>();
builder.Services.AddSingleton<PlayerProfileRequests>();
builder.Services.AddSingleton(FriendshipContent.Load(Path.Combine(contentDirectory, "friendship-content.json")));
builder.Services.AddSingleton<ActiveFriendships>();
builder.Services.AddSingleton<FriendshipPoints>();
builder.Services.AddSingleton<FriendshipRequests>();
var itemIndex = ItemIndexContent.Load(Path.Combine(contentDirectory, "item-index.json.gz"));
builder.Services.AddSingleton(EquipmentLabels.Load(Path.Combine(contentDirectory, "equipment-labels-zh-cn.json"), itemIndex));
if (itemIndex.ClientVersion != clientVersion)
    throw new InvalidDataException($"item-index.json.gz: client_version expected {clientVersion}.");
builder.Services.AddSingleton(itemIndex);
builder.Services.AddSingleton(new RewardConfiguration(dataDirectory, itemIndex));
builder.Services.AddSingleton(InventoryCapacityContent.Load(Path.Combine(contentDirectory, "inventory-capacity-content.json"), itemIndex));
builder.Services.AddSingleton<InventoryCapacityService>();
builder.Services.AddSingleton(LobbyThemeContent.Load(Path.Combine(contentDirectory, "lobby-theme-content.json"), itemIndex));
builder.Services.AddSingleton<LobbyThemeService>();
builder.Services.AddSingleton(TimelineContent.Load(Path.Combine(contentDirectory, "timeline-content.json"), itemIndex));
var timelineCatalogPath = builder.Configuration["MFF:TimelineOpponentCatalog"];
builder.Services.AddSingleton(service => TimelineOpponentCatalog.Load(string.IsNullOrWhiteSpace(timelineCatalogPath)
    ? Path.Combine(dataDirectory, TimelineOpponentCatalog.FileName)
    : Path.GetFullPath(timelineCatalogPath, builder.Environment.ContentRootPath), service.GetRequiredService<TimelineContent>()));
builder.Services.AddSingleton<TimelineState>();
builder.Services.AddSingleton<TimelineBattleService>();
builder.Services.AddSingleton<TimelineWeeks>();
builder.Services.AddSingleton<TimelineRequests>();
builder.Services.AddSingleton<HeroStrength>();
builder.Services.AddSingleton<HeroStrengthRequests>();
builder.Services.AddSingleton<PopularityRanking>();
builder.Services.AddSingleton<PopularityRankStore>();
builder.Services.AddSingleton<PopularityRankRequests>();
builder.Services.AddSingleton(DailyAchievementContent.Load(Path.Combine(contentDirectory, "daily-achievement-content.json"), itemIndex));
builder.Services.AddSingleton<DailyAchievements>();
builder.Services.AddSingleton(AchievementContent.Load(Path.Combine(contentDirectory, "achievement-content.json.gz"), itemIndex));
builder.Services.AddSingleton<Achievements>();
builder.Services.AddSingleton<DailyAchievementRequests>();
builder.Services.AddSingleton(TimedActivityContent.Load(Path.Combine(contentDirectory, "timed-activity-content.json"), itemIndex));
builder.Services.AddSingleton<TimedActivities>();
builder.Services.AddSingleton<TimedActivityRequests>();
builder.Services.AddSingleton(EventDiceContent.Load(Path.Combine(contentDirectory, "event-dice-content.json"), itemIndex));
builder.Services.AddSingleton<EventDiceRequests>();
builder.Services.AddSingleton(PassContent.Load(Path.Combine(contentDirectory, "pass-content.json.gz"), itemIndex));
builder.Services.AddSingleton<FuturePassService>();
builder.Services.AddSingleton<WeeklyPassService>();
builder.Services.AddSingleton(MFFemulator.Game.WorldEvent.WorldEventSchedule.Load(
    Path.Combine(contentDirectory, "world-event-schedule.json"), itemIndex));
builder.Services.AddSingleton<PassRequests>();
builder.Services.AddSingleton(SessionActivityContent.Load(Path.Combine(contentDirectory, "session-activity-content.json"), itemIndex));
builder.Services.AddSingleton<AttendanceService>();
builder.Services.AddSingleton<DailyQuizService>();
builder.Services.AddSingleton<SessionActivityRequests>();
builder.Services.AddSingleton(GiantBossContent.Load(Path.Combine(contentDirectory, "giant-boss-content.json.gz"), itemIndex));
builder.Services.AddSingleton<GiantBossLobby>();
builder.Services.AddSingleton<GiantBossRooms>();
builder.Services.AddSingleton<IGiantBossSoloRooms>(sp => sp.GetRequiredService<GiantBossRooms>());
builder.Services.AddSingleton<GiantBossRoomHost>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<GiantBossRoomHost>());
builder.Services.AddSingleton<GiantBossBattleService>();
builder.Services.AddSingleton<GiantBossRequests>();
builder.Services.AddSingleton(WarzoneContent.Load(Path.Combine(contentDirectory, "warzone-content.json.gz"),
    itemIndex.ClientVersion, itemIndex.Source.BundleSha256));
builder.Services.AddSingleton<WarzoneService>();
builder.Services.AddSingleton<IWarzoneAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton<WarzoneBattleService>();
builder.Services.AddSingleton<WarzoneRequests>();
builder.Services.AddSingleton(ShieldLevelContent.Load(Path.Combine(contentDirectory, "shield-level-content.json"),
    itemIndex.ClientVersion, itemIndex.Source.BundleSha256));
builder.Services.AddSingleton<ShieldProgression>();
builder.Services.AddSingleton(AllianceContent.Load(Path.Combine(contentDirectory, "alliance-content.json.gz"), itemIndex));
builder.Services.AddSingleton<AllianceService>();
builder.Services.AddSingleton<AllianceBattleService>();
builder.Services.AddSingleton<AllianceDominationService>();
builder.Services.AddSingleton<AllianceSupportService>();
builder.Services.AddSingleton<AllianceRequests>();
builder.Services.AddSingleton<TeamBattleArenaLineups>();
builder.Services.AddSingleton<ITeamBattleArenaAccountStore>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddSingleton(TeamBattleArenaContent.Load(Path.Combine(contentDirectory, "team-battle-arena-content.json"), itemIndex));
builder.Services.AddSingleton<TeamBattleArenaBattles>();
builder.Services.AddSingleton<TeamBattleArenaRequests>();
builder.Services.AddSingleton(services =>
{
    var items = services.GetRequiredService<ItemIndexContent>();
    var defaults = services.GetRequiredService<WarContent>().LocalItemDraws(items);
    return LocalRewardPool.Load(dataDirectory, items, defaults[LocalRewardPool.Id]);
});
builder.Services.AddSingleton(services =>
{
    var items = services.GetRequiredService<ItemIndexContent>();
    var packages = ItemPackageContent.Load(Path.Combine(contentDirectory, "point-shop-content.json.gz"), items);
    var war = services.GetRequiredService<WarContent>();
    var draws = packages.Draws.ToDictionary(entry => entry.Key, entry => entry.Value);
    foreach (var (pool, rewards) in war.StoryBoxDraws.Concat(war.LocalItemDraws(items)))
        if (!draws.TryAdd(pool, rewards))
            throw new InvalidDataException($"Story-box pool {pool} collides with an existing item package.");
    draws[LocalRewardPool.Id] = services.GetRequiredService<LocalRewardPool>().Effective;
    var stageMailPools = services.GetRequiredService<StoryContent>().Stages
        .SelectMany(stage => stage.FirstRewards.Concat(stage.ClearRewards))
        .Where(row => row.Type == 300).Select(row => row.Value).Distinct().ToArray();
    var mailboxSource = MailboxContent.Load(Path.Combine(contentDirectory, "mailbox-content.json.gz"), items);
    var emblemSource = services.GetRequiredService<EmblemContent>();
    var ownedPools = mailboxSource.LocalRandom.Keys
        .Concat(services.GetRequiredService<WorldBossContent>().Draws.Keys)
        .Concat(services.GetRequiredService<ShadowlandContent>().Draws.Keys)
        .Concat(services.GetRequiredService<CinematicBattleContent>().Draws.Keys)
        .Concat(services.GetRequiredService<AllianceContent>().Draws.Keys)
        .Concat(stageMailPools).Concat(draws.Keys).Concat(packages.HeroMailDraws.Keys);
    var supplemental = SupplementalSupplyDraws.Load(Path.Combine(contentDirectory, "supplemental-supply-draws.json.gz"),
        items, packages.ProbabilityRevision, services.GetRequiredService<IReadOnlySet<int>>(), ownedPools,
        mailboxSource, emblemSource, services.GetRequiredService<JarvisContent>());
    foreach (var (pool, rewards) in supplemental.Draws) draws.Add(pool, rewards);
    services.GetRequiredService<RewardConfiguration>().ApplyPackages(draws, packages, supplemental.EqualPoolIds, out var heroDraws);
    var heroChoices = packages.ShopHeroChoices.Concat(war.EpicStarterChoices).ToDictionary();
    var boxDelivery = war.StoryBoxDraws.Keys.ToDictionary(pool => pool, _ => new BoxRecoveryDelivery(1, DeliverContents: true));
    foreach (var upgrade in war.DispatchLevels.Values.Select(level => level.Reward).Where(reward => reward.Type == 300)
        .Select(reward => reward.Value).Distinct())
        boxDelivery.Add(upgrade, new BoxRecoveryDelivery(DispatchService.UpgradeMailSource));
    var crafting = services.GetRequiredService<CraftingContent>();
    foreach (var pool in stageMailPools)
    {
        if (!draws.ContainsKey(pool) && crafting.Pools.TryGetValue(pool, out var candidates))
        {
            if (candidates.Count == 0 || candidates.Any(x => x.Quantity < 1 || x.Weight < 0) ||
                candidates.Sum(x => x.Weight) != 1_000_000 || crafting.ProbabilityRevision != packages.ProbabilityRevision)
                throw new InvalidDataException($"Incompatible story reward pool {pool} in crafting-content.json.");
            draws.Add(pool, candidates.Select(x => new ShopReward(100, x.ItemId, x.Quantity, Weight: x.Weight)).ToArray());
        }
        boxDelivery.Add(pool, new BoxRecoveryDelivery(11));
    }
    if (boxDelivery.Keys.Any(pool => !draws.ContainsKey(pool)))
        throw new InvalidDataException($"Missing mailbox random pool(s): {string.Join(",", boxDelivery.Keys.Except(draws.Keys))}.");
    return packages with { Draws = draws, HeroMailDraws = heroDraws, ShopHeroChoices = heroChoices, NonInventoryDraws = boxDelivery };
});
builder.Services.AddSingleton<GameMasterService>();
builder.Services.AddSingleton<GameMasterDelivery>();
builder.Services.AddSingleton<GameMasterEquipment>();
builder.Services.AddSingleton(ItemAudit.Build);
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().Apply(StoryContent.Load(
    Path.Combine(contentDirectory, "story-content.json"))));
builder.Services.AddSingleton<StoryService>();
builder.Services.AddSingleton<StoryPiecesService>();
builder.Services.AddSingleton(TeamContent.Load(
    Path.Combine(contentDirectory, "team-response.json")));
builder.Services.AddSingleton<TeamService>();
builder.Services.AddSingleton(services =>
{
    var items = services.GetRequiredService<ItemIndexContent>();
    return TeamRosterRules.Load(Path.Combine(contentDirectory, "team-rules.json"),
        items.ClientVersion, items.Source.BundleSha256);
});
builder.Services.AddSingleton<TeamRosterService>();
builder.Services.AddSingleton(SkillContent.Load(
    Path.Combine(contentDirectory, "skill-content.json")));
builder.Services.AddSingleton<SkillService>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(
    HeroGrowthContent.Load(Path.Combine(contentDirectory, "hero-growth-content.json"))));
builder.Services.AddSingleton<HeroGrowthService>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(
    HeroAddonContent.Load(Path.Combine(contentDirectory, "hero-addon-content.json"))));
builder.Services.AddSingleton<HeroAddonService>();
builder.Services.AddSingleton<HeroAddonRequests>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(
    EquipmentContent.Load(Path.Combine(contentDirectory, "equipment-content.json"))));
builder.Services.AddSingleton<EquipmentService>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(UruContent.Load(
    Path.Combine(contentDirectory, "uru-content.json"),
    services.GetRequiredService<EquipmentContent>(), itemIndex)));
builder.Services.AddSingleton<UruService>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(ArtifactContent.Load(
    Path.Combine(contentDirectory, "artifact-content.json"),
    itemIndex)));
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(ArtifactPrimaryWeights.Load(
    Path.Combine(contentDirectory, "artifact-primary-weights.json"),
    services.GetRequiredService<ArtifactContent>())));
builder.Services.AddSingleton<ArtifactService>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(SpecialEquipmentContent.Load(
    Path.Combine(contentDirectory, "special-equipment-content.json"),
    itemIndex)));
builder.Services.AddSingleton<SpecialEquipmentService>();
var baselineCards = ComicCardContent.Load(Path.Combine(contentDirectory, "comic-card-content.json.gz"), itemIndex);
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(baselineCards));
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(ComicCardProbabilities.Load(
    Path.Combine(contentDirectory, "official-probability-catalog.json.gz"), baselineCards)));
builder.Services.AddSingleton<ComicCardService>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(SwordContent.Load(
    Path.Combine(contentDirectory, "sword-content.json"),
    itemIndex)));
builder.Services.AddSingleton<SwordService>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(JarvisContent.Load(
    Path.Combine(contentDirectory, "jarvis-content.json.gz"),
    itemIndex)));
builder.Services.AddSingleton<JarvisService>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().Apply(EmblemContent.Load(
    Path.Combine(contentDirectory, "emblem-content.json.gz"),
    itemIndex)));
builder.Services.AddSingleton<RewardInventory>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().Apply(
    StageCollectionContent.Load(Path.Combine(contentDirectory, "stage-collection-content.json.gz"), itemIndex)));
builder.Services.AddSingleton<StageCollectionService>();
builder.Services.AddSingleton<EventTokenArchiveService>();
builder.Services.AddSingleton<StageCollectionRequests>();
builder.Services.AddSingleton<EmblemService>();
builder.Services.AddSingleton(services =>
{
    var mailboxContent = MailboxContent.Load(Path.Combine(contentDirectory, "mailbox-content.json.gz"), itemIndex);
    var existing = services.GetRequiredService<ItemPackageContent>().Draws;
    var bossDraws = services.GetRequiredService<WorldBossContent>().Draws;
    var ordinaryDraws = services.GetRequiredService<ShadowlandContent>().Draws
        .Concat(services.GetRequiredService<CinematicBattleContent>().Draws)
        .Concat(services.GetRequiredService<AllianceContent>().Draws)
        .Where(pair => !existing.ContainsKey(pair.Key));
    foreach (var (pool, rows) in bossDraws.Concat(ordinaryDraws))
        mailboxContent.LocalRandom.TryAdd(pool, rows.Select(row =>
            new WeightedMailReward(row.Weight, new MailReward(row.Type, row.Value, row.Quantity, row.Highlight, row.Jackpot))).ToArray());
    foreach (var (pool, reward) in services.GetRequiredService<SessionActivityContent>().AttendanceOnlyDraws)
        mailboxContent.LocalRandom.TryAdd(pool, [new WeightedMailReward(1_000_000,
            new MailReward(reward.Type, reward.Value, reward.Quantity))]);
    return services.GetRequiredService<RewardConfiguration>().Apply(mailboxContent,
        services.GetRequiredService<ItemPackageContent>(), services.GetRequiredService<EmblemContent>());
});
builder.Services.AddSingleton<MailboxService>();
builder.Services.AddSingleton<MailboxResponses>();
builder.Services.AddSingleton(services => AgentContent.Load(
    Path.Combine(contentDirectory, "agent-content.json.gz"),
    services.GetRequiredService<ItemIndexContent>()));
builder.Services.AddSingleton<AgentService>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(UruComposeContent.Load(
    Path.Combine(contentDirectory, "uru-compose-weights.json"),
    services.GetRequiredService<UruContent>())));
builder.Services.AddSingleton<EquipmentResponses>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(
    HeroTypeContent.Load(Path.Combine(contentDirectory, "hero-type-content.json"))));
builder.Services.AddSingleton<HeroTypeService>();
builder.Services.AddSingleton<HeroTypeResponses>();
builder.Services.AddSingleton(HigherGrowthContent.Load(
    Path.Combine(contentDirectory, "higher-growth-content.json")));
builder.Services.AddSingleton<HigherGrowthService>();
builder.Services.AddSingleton(services => HeroClosureContent.Load(
    Path.Combine(contentDirectory, "hero-closure-content.json"),
    services.GetRequiredService<HigherGrowthContent>()));
builder.Services.AddSingleton<HeroAwakeningService>();
builder.Services.AddSingleton<PotentialTicketService>();
builder.Services.AddSingleton<HeroPromotionTicketService>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(UniformContent.Load(
    Path.Combine(contentDirectory, "uniform-content.json"),
    services.GetRequiredService<HigherGrowthContent>())));
builder.Services.AddSingleton(services => UniformShopContent.Load(
    Path.Combine(contentDirectory, "uniform-shop.json"),
    services.GetRequiredService<UniformContent>()));
builder.Services.AddSingleton(services => new UniformService(services.GetRequiredService<IHeroGrowthAccountStore>(),
    services.GetRequiredService<UniformContent>(), services.GetRequiredService<UniformShopContent>(),
    services.GetRequiredService<HigherGrowthContent>(), itemIndex, squads: services.GetRequiredService<SquadService>(),
    effectiveShop: () => services.GetRequiredService<LocalShopConfiguration>().Uniforms));
builder.Services.AddSingleton(services => UniformCollectionContent.Load(
    Path.Combine(contentDirectory, "uniform-collection-content.json"), services.GetRequiredService<UniformContent>()));
builder.Services.AddSingleton<UniformCollectionService>();
builder.Services.AddSingleton<UniformCollectionRequests>();
builder.Services.AddSingleton<NativeHeroShop>();
builder.Services.AddSingleton(services =>
{
    var uniforms = services.GetRequiredService<UniformShopContent>();
    var points = services.GetRequiredService<ShopRedemptionContent>();
    var catalog = ShopCatalog.Load(Path.Combine(contentDirectory, "shop-content.json.gz"),
        Path.Combine(contentDirectory, "shop-emblem-weights.json"), uniforms, itemIndex,
        services.GetRequiredService<RewardInventory>(), services.GetRequiredService<EmblemContent>(),
        points, services.GetRequiredService<NativeHeroShop>(), services.GetRequiredService<CinematicBattleContent>(),
        allianceDrawsPath: Path.Combine(contentDirectory, "alliance-shop-draws.json"),
        rewardConfiguration: services.GetRequiredService<RewardConfiguration>(),
        mailbox: services.GetRequiredService<MailboxService>(), jarvis: services.GetRequiredService<JarvisContent>(),
        packages: services.GetRequiredService<ItemPackageContent>(),
        eventQuestShopPath: Path.Combine(contentDirectory, "event-quest-shop.json"));
    return new LocalShopConfiguration(dataDirectory, catalog, uniforms, points, itemIndex,
        services.GetRequiredService<MailboxService>(), services.GetRequiredService<WarContent>(),
        services.GetRequiredService<RewardInventory>());
});
builder.Services.AddSingleton(services => services.GetRequiredService<LocalShopConfiguration>().Catalog);
builder.Services.AddSingleton(services => new ShopService(services.GetRequiredService<IHeroGrowthAccountStore>(),
    services.GetRequiredService<ShopCatalog>().Offers, services.GetRequiredService<ItemIndexContent>(),
    services.GetRequiredService<RewardInventory>(), services.GetRequiredService<EmblemService>(),
    services.GetRequiredService<LocalShopConfiguration>().Redemption.Offers, services.GetRequiredService<ShopRedemptionContent>().Progress,
    services.GetRequiredService<MailboxService>(), services.GetRequiredService<NativeHeroShop>(),
    cinematic: services.GetRequiredService<CinematicBattleContent>(), uniforms: services.GetRequiredService<UniformService>(),
    allianceAccounts: services.GetRequiredService<IAllianceAccountStore>(), allianceContent: services.GetRequiredService<AllianceContent>(),
    heroRewards: services.GetRequiredService<CraftingHeroRewards>(), swords: services.GetRequiredService<SwordService>(),
    jarvis: services.GetRequiredService<JarvisService>(), squads: services.GetRequiredService<SquadService>()));
builder.Services.AddSingleton(services => new ShopResponses(services.GetRequiredService<ShopCatalog>(),
    services.GetRequiredService<ShopService>(), services.GetRequiredService<StartupResponses>(),
    services.GetRequiredService<LocalShopConfiguration>().Redemption));
builder.Services.AddSingleton(services => ShopRedemptionContent.Load(
    Path.Combine(contentDirectory, "point-shop-content.json.gz"),
    services.GetRequiredService<UniformShopContent>(),
    services.GetRequiredService<ItemIndexContent>(), services.GetRequiredService<ItemPackageContent>(),
    services.GetRequiredService<RewardInventory>(), services.GetRequiredService<MailboxService>(),
    services.GetRequiredService<PassContent>()));
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(SquadContent.Load(
    Path.Combine(contentDirectory, "squad-content.json"),
    services.GetRequiredService<HigherGrowthContent>(), itemIndex)));
builder.Services.AddSingleton<SquadService>();
builder.Services.AddSingleton(services =>
{
    var items = services.GetRequiredService<ItemIndexContent>();
    return TutorialContent.Load(Path.Combine(contentDirectory, "tutorial-content.json"),
        items.ClientVersion, items.Source.BundleSha256);
});
builder.Services.AddSingleton<AccountGuideService>();
builder.Services.AddSingleton(GuidedTaskContent.Load(Path.Combine(contentDirectory, "guided-tasks.json"), itemIndex));
builder.Services.AddSingleton<GrowthMissionService>();
builder.Services.AddSingleton<GuidedTaskRequests>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().Apply(CraftingContent.Load(
    Path.Combine(contentDirectory, "crafting-content.json"),
    itemIndex)));
builder.Services.AddSingleton<CraftingService>();
builder.Services.AddSingleton<CraftingHeroRewards>();
builder.Services.AddSingleton<CraftingRequests>();
builder.Services.AddSingleton<ItemPackageService>();
builder.Services.AddSingleton<ItemUseDispatcher>();
builder.Services.AddSingleton<SharedInventoryDispatcher>();
builder.Services.AddSingleton<HigherGrowthResponses>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().ApplyEquipment(
    Iso8Content.Load(Path.Combine(contentDirectory, "iso8-content.json"))));
builder.Services.AddSingleton<Iso8Service>();
builder.Services.AddSingleton(new HeroGrowthResponses(
    Path.Combine(contentDirectory, "hero-growth-shapes.json")));
builder.Services.AddRazorPages();
builder.Services.AddSingleton<MffPacketCodec>();
builder.Services.AddSingleton(new StartupResponses(
    Path.Combine(contentDirectory, "startup-responses.json")));
builder.Services.AddSingleton(services => new PowerSavingThemeService(services.GetRequiredService<IHeroGrowthAccountStore>(),
    services.GetRequiredService<ItemIndexContent>(),
    (int)services.GetRequiredService<StartupResponses>().Copy("Login2", 0)["desc"]!["currThemeID"]!));
builder.Services.AddSingleton(services =>
{
    var items = services.GetRequiredService<ItemIndexContent>();
    return services.GetRequiredService<RewardConfiguration>().Apply(
        WarContent.Load(Path.Combine(contentDirectory, "war-content.json.gz"), items.ClientVersion, items.Source.BundleSha256),
        services.GetRequiredService<StoryContent>());
});
builder.Services.AddSingleton(services => new WarMissionService(services.GetRequiredService<IHeroGrowthAccountStore>(),
    services.GetRequiredService<WarContent>(), services.GetRequiredService<RewardInventory>(),
    services.GetRequiredService<MailboxService>(),
    services.GetRequiredService<StartupResponses>().Copy("Login", 0)["desc"]!["fInfo"]!.AsObject(),
    services.GetRequiredService<EpicQuestActivities>(), services.GetRequiredService<FuturePassService>()));
builder.Services.AddSingleton(services => new DynamicStoryService(services.GetRequiredService<IHeroGrowthAccountStore>(),
    services.GetRequiredService<WarContent>(), services.GetRequiredService<WarMissionService>(),
    services.GetRequiredService<EmblemService>(),
    services.GetRequiredService<StartupResponses>().Copy("Login", 0)["desc"]!["dynamicStoryInfo"]!.AsObject(),
    services.GetRequiredService<ItemPackageContent>(), services.GetRequiredService<MailboxService>()));
builder.Services.AddSingleton<WarBattleService>();
builder.Services.AddSingleton<HiddenStoryService>();
builder.Services.AddSingleton(RiftStoneContent.Load(Path.Combine(contentDirectory, "rift-stone-content.json.gz"), itemIndex));
builder.Services.AddSingleton<RiftStoneService>();
builder.Services.AddSingleton<RiftStoneRequests>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().Apply(
    WorldBossContent.Load(Path.Combine(contentDirectory, "world-boss-content.json.gz"), itemIndex)));
builder.Services.AddSingleton<WorldBossPotentialService>();
builder.Services.AddSingleton<WorldBossRankStore>();
builder.Services.AddSingleton<WorldBossService>();
builder.Services.AddSingleton<WorldBossRequests>();
builder.Services.AddSingleton(services => services.GetRequiredService<RewardConfiguration>().Apply(
    ShadowlandContent.Load(Path.Combine(contentDirectory, "shadowland-content.json.gz"), itemIndex)));
builder.Services.AddSingleton<ShadowlandService>();
builder.Services.AddSingleton<ShadowlandRequests>();
builder.Services.AddSingleton(ZombieRules.Load(Path.Combine(contentDirectory, "zombie-survival-content.json.gz"), itemIndex));
builder.Services.AddSingleton<ZombieSurvivalService>();
builder.Services.AddSingleton<ZombieSurvivalRequests>();
builder.Services.AddSingleton(CinematicBattleContent.Load(Path.Combine(contentDirectory, "cinematic-content.json.gz"), itemIndex));
builder.Services.AddSingleton<CinematicBattleService>();
builder.Services.AddSingleton<CinematicBattleRequests>();
builder.Services.AddSingleton<IReadOnlySet<int>>(itemIndex.Items
    .Where(row => row.ItemType == SpecialIconService.ItemType && row.UseValue == row.ItemId)
    .Select(row => row.ItemId).ToHashSet());
builder.Services.AddSingleton<SpecialIconService>();
builder.Services.AddSingleton<SpecialIconRequests>();
builder.Services.AddSingleton<DispatchService>();
builder.Services.AddSingleton(services => new DispatchStoreService(services.GetRequiredService<IAccountReceiptStore>(),
    services.GetRequiredService<WarContent>(), services.GetRequiredService<RewardInventory>(),
    listed: services.GetRequiredService<LocalShopConfiguration>().IsDispatchListed));
builder.Services.AddSingleton<EpicQuestService>();
builder.Services.AddSingleton<EpicQuestActivities>();
builder.Services.AddSingleton<DispatchHandler>();
builder.Services.AddSingleton<WarResponses>();
builder.Services.AddSingleton(services => new Iso8PopularRankResponses(
    Path.Combine(contentDirectory, "iso8-popular-rank.json"),
    services.GetRequiredService<StartupResponses>()));
builder.Services.AddSingleton<AccountResponses>();

var app = builder.Build();
// Baseline tables must describe the same extraction. Historical response shapes are checked separately.
void CheckSource(string file, string? version, string? hash)
{
    if (version != clientVersion) throw new InvalidDataException($"{file}: sourceVersion expected {clientVersion}.");
    if (!string.Equals(hash, itemIndex.Source.BundleSha256, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException($"{file}: bundleSha256 differs from item-index.json.gz.");
}
var campaign = app.Services.GetRequiredService<StoryContent>();
CheckSource("story-content.json", campaign.SourceVersion, campaign.BundleSha256);
var skills = app.Services.GetRequiredService<SkillContent>();
CheckSource("skill-content.json", skills.SourceVersion, skills.BundleSha256);
var growth = app.Services.GetRequiredService<HeroGrowthContent>();
CheckSource("hero-growth-content.json", growth.SourceVersion, growth.BundleSha256);
var addon = app.Services.GetRequiredService<HeroAddonContent>();
CheckSource("hero-addon-content.json", addon.SourceVersion, addon.BundleSha256);
var equipment = app.Services.GetRequiredService<EquipmentContent>();
CheckSource("equipment-content.json", equipment.SourceVersion, equipment.BundleSha256);
var types = app.Services.GetRequiredService<HeroTypeContent>();
CheckSource("hero-type-content.json", types.SourceVersion, types.BundleSha256);
var higher = app.Services.GetRequiredService<HigherGrowthContent>();
CheckSource("higher-growth-content.json", higher.SourceVersion, higher.BundleSha256);
var iso = app.Services.GetRequiredService<Iso8Content>();
CheckSource("iso8-content.json", iso.SourceVersion, iso.BundleSha256);
// Resolve the new content before opening or migrating an account database.
_ = app.Services.GetRequiredService<ShopResponses>();
_ = app.Services.GetRequiredService<ItemUseDispatcher>();
_ = app.Services.GetRequiredService<WarResponses>();
app.Services.GetRequiredService<DynamicStoryService>().ValidateRewards();
_ = app.Services.GetRequiredService<TutorialContent>();
_ = app.Services.GetRequiredService<TeamRosterRules>();
_ = app.Services.GetRequiredService<CraftingContent>();
_ = app.Services.GetRequiredService<SquadContent>();
_ = app.Services.GetRequiredService<AgentContent>();
_ = app.Services.GetRequiredService<SwordContent>();
_ = app.Services.GetRequiredService<JarvisContent>();
_ = app.Services.GetRequiredService<HeroClosureContent>();
_ = app.Services.GetRequiredService<UruComposeContent>();
_ = app.Services.GetRequiredService<Iso8PopularRankResponses>();
var localPool = app.Services.GetRequiredService<LocalRewardPool>();
app.Logger.LogInformation("Reward pool {Pool} local override {Override}, {Count} candidates",
    LocalRewardPool.Id, localPool.Overridden, localPool.Effective.Length);
var mailbox = app.Services.GetRequiredService<MailboxService>();
foreach (var (pool, delivery) in app.Services.GetRequiredService<ItemPackageContent>().NonInventoryDraws)
    if (!delivery.DeliverContents) mailbox.ValidateRandomPool(pool);
_ = app.Services.GetRequiredService<StageCollectionContent>();
_ = app.Services.GetRequiredService<ArtifactPrimaryWeights>();
_ = app.Services.GetRequiredService<ComicCardProbabilities>();
app.Services.GetRequiredService<RewardConfiguration>().Seal();
var items = app.Services.GetRequiredService<ItemIndexContent>();

app.Lifetime.ApplicationStopped.Register(writerLease.Dispose);
if (developmentLease is not null)
    app.Lifetime.ApplicationStopped.Register(developmentLease.Dispose);
await using (var scope = app.Services.CreateAsyncScope())
{
    var services = scope.ServiceProvider;
    await using var db = await services.GetRequiredService<IDbContextFactory<GameDbContext>>().CreateDbContextAsync();
    var backups = Path.Combine(dataDirectory, "backups");
    var upgrade = new UpgradeSession(db, backups);
    try
    {
        upgrade.Stage = "reward-boxes";
        var boxes = await RewardBoxMigration.MoveLegacyBoxesAsync(db, services.GetRequiredService<MailboxService>(),
            services.GetRequiredService<ItemPackageContent>().NonInventoryDraws,
            services.GetRequiredService<TimeProvider>().GetUtcNow().ToUnixTimeSeconds(), backups, upgrade: upgrade);
        upgrade.Stage = "unlimited-stacks";
        var stacks = await UnlimitedStackMigration.MergeLegacyAsync(db, items, backups, upgrade: upgrade);
        await upgrade.ApplySchemaAsync();
        upgrade.Stage = "story-runs";
        var stories = await StoryRunMigration.MigrateLegacyAsync(db, backups, upgrade: upgrade);
        await upgrade.EnsureSelectionAsync();
        app.Logger.LogInformation(
            "Data {Data}, client {Client} build 280093, content {Content} schema {Revision} bundle {Bundle}, server {Server}, EF {Schema}, boxes {Boxes}, stacks {Stacks}, story accounts {Stories}, backup {Backup}",
            dataDirectory, clientVersion, contentDirectory, items.SchemaVersion, items.Source.BundleSha256,
            typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion,
            (await db.Database.GetAppliedMigrationsAsync()).LastOrDefault(), boxes is not null, stacks is not null,
            stories.Accounts, upgrade.BackupPath ?? "none");
    }
    catch
    {
        app.Logger.LogError("Database startup failed during {Stage}, pre-upgrade backup: {Backup}",
            upgrade.Stage, upgrade.BackupPath ?? "none");
        throw;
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
app.MapGet("/health", () => Results.Ok(new { status = "running", clientVersion }));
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
