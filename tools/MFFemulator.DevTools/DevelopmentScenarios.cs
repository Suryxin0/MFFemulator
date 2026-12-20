using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.CinematicBattle;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Shadowland;
using MFFemulator.Game.Story;
using MFFemulator.Game.ZombieSurvival;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.DevTools;

public sealed record DevelopmentManifest(string Kind, int Version, string Directory, string SnapshotSha256,
    string ContentSha256, string Notice, IReadOnlyList<DevelopmentScenario> Scenarios);
public sealed record DevelopmentScenario(long AccountId, string Name, int Tier, int Level, int Potential,
    int EquipmentRank, long HeroId);

// Standalone tool, never registered with the game server. Creation is allowed
// only in a new/empty directory. No command accepts a source player database.
public static class DevelopmentScenarios
{
    public const string Marker = "development-scenarios.json";
    private const string Kind = "MFFemulator-isolated-development-only";
    private const string Snapshot = "initial-snapshot.db";

    public static async Task<DevelopmentManifest> CreateAsync(string directory, string contentDirectory, bool heroClosure = false,
        bool uniforms = false, bool uru = false, bool artifact = false, bool specialEquipment = false, bool comicCards = false,
        bool accountProgression = false, bool mailboxAgent = false, bool squadCrafting = false, bool shop = false,
        bool challenge = false)
    {
        directory = Path.GetFullPath(directory);
        if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Creation does not follow a linked development directory.");
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new InvalidOperationException("Create requires a new or empty directory; existing saves are never overwritten.");
        var content = HigherGrowthContent.Load(Path.Combine(contentDirectory, "higher-growth-content.json"));
        var equipment = EquipmentContent.Load(Path.Combine(contentDirectory, "equipment-content.json"));
        var basic = HeroGrowthContent.Load(Path.Combine(contentDirectory, "hero-growth-content.json"));
        var types = HeroTypeContent.Load(Path.Combine(contentDirectory, "hero-type-content.json"));
        var index = ItemIndexContent.Load(Path.Combine(contentDirectory, "item-index.json.gz"));
        var iso8 = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(contentDirectory, "iso8-content.json")))!.AsObject();
        var closureContent = heroClosure ? HeroClosureContent.Load(
            Path.Combine(contentDirectory, "hero-closure-content.json"), content) : null;
        var template = StarterTemplateLoader.Load(Path.Combine(contentDirectory, "starter-template.json"));
        Directory.CreateDirectory(directory);
        using var lease = Lease(directory);
        var factory = new Contexts(DatabaseOptions(directory));
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            db.ServerStates.Add(new ServerState()); await db.SaveChangesAsync();
        }
        using var accounts = new AccountAdministration(factory, template, TimeProvider.System, Path.Combine(directory, "backups"));
        var scenarios = new List<DevelopmentScenario>();
        long? selectedChallenge = null;
        if (!uniforms && !uru && !artifact && !specialEquipment && !comicCards && !accountProgression && !mailboxAgent &&
            !squadCrafting && !shop && !challenge)
        foreach (var (name, tier, level, pg, rank) in new[]
        { ("first-potential", 2, 60, 0, 20), ("second-potential", 3, 70, 6, 25), ("third-potential", 4, 80, 12, 30) })
        {
            // Hulk has all three potential bands in the current
            // configuration. Identity is looked up, never hard-coded by ID.
            const int group = 2;
            var form = content.Heroes.Values.Single(x => x.Group == group && x.Uniform == 0 && x.Tier == tier && x.Grade == 6);
            var id = await accounts.CreateAsync("[DEV ONLY] " + name);
            await accounts.SelectAsync(id);
            var session = await accounts.OpenSelectedSessionAsync();
            await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
            {
                var value = basic.Summons[group].Hero.DeepClone().AsObject();
                foreach (var field in new[] { "id", "lv", "exp" }) value.Remove(field);
                value["grade"] = 6; value["aLv"] = 6; value["mLv"] = level;
                value["pg"] = pg; value["psp"] = heroClosure ? 0 : content.Potentials[$"{group}:{pg + 1}"].SearchPoints;
                value["skill"] = new JsonArray(form.Skills.Take(6).Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
                foreach (var node in value["equipments"]!.AsArray())
                {
                    var gear = node!.AsObject(); var slot = (int)gear["type"]!;
                    var target = equipment.Equipment.Values.Single(x => x.Group == group && x.Slot == slot && x.Rank == rank);
                    gear["id"] = target.Id; gear["ep"] = 0;
                    var options = new List<string>(); int? inherited = null;
                    foreach (var step in equipment.Equipment.Values.Where(x => x.Group == group && x.Slot == slot
                        && x.Rank <= rank && x.OptionGroup != 0).OrderBy(x => x.Rank))
                    {
                        var option = inherited is { } type ? equipment.Options[step.OptionGroup].Single(x => x.Type == type)
                            : equipment.Options[step.OptionGroup][0];
                        inherited = option.Type; options.Add($"{step.OptionGroup}-{option.Type}-{option.Minimum}");
                    }
                    gear["opt"] = string.Join(',', options);
                }
                account.Characters.Clear();
                account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id,
                    Level = level, Experience = 0, DetailsJson = value.ToJsonString() });
                // These scenarios replace the starter roster with base Hulk.
                // Do not retain uniforms belonging to the removed starter heroes.
                if (account.Progress.SingleOrDefault(x => x.Name == "costumeInfo") is { } costumes)
                    costumes.ValueJson = "[]";
                var profile = account.Progress.Single(x => x.Name == "accountInfo");
                var p = JsonNode.Parse(profile.ValueJson)!.AsObject();
                p["heroID"] = new JsonArray(Enumerable.Range(0, 15).Select(i => (JsonNode)JsonValue.Create(i == 0 ? form.Id : 0L)!).ToArray());
                p["repHeroId"] = form.Id; p["startIdx"] = new JsonArray(0, 0, 0, 0, 0); p["curDeckNo"] = 1;
                profile.ValueJson = p.ToJsonString();
                var clears = new JsonArray(types.UnlockConditions.Where(x => x.Key.StartsWith("UNLOCK_", StringComparison.Ordinal))
                    .Select(x => x.Value).Distinct().Order().Select(stage => (JsonNode)new JsonObject
                    { ["id"] = stage, ["cc"] = 1, ["br"] = 3 }).ToArray());
                var stageInfo = account.Progress.Single(x => x.Name == "stagePlayInfo");
                var stageValue = JsonNode.Parse(stageInfo.ValueJson)!.AsObject();
                stageValue["stageClearInfo"] = clears; stageInfo.ValueJson = stageValue.ToJsonString();
                account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "developmentScenario",
                    ValueJson = new JsonObject { ["name"] = name, ["synthetic"] = true,
                        ["notice"] = "Artificial prerequisite state, NOT natural gameplay completion." }.ToJsonString() });
                CurrencyChanges.Add(account, "gcoin", 1_000_000_000 - account.Balances.Single(x => x.Resource == "gcoin").Amount);
                account.Items.Clear();
                var materialIds = content.Potentials.Where(x => x.Key.StartsWith(group + ":", StringComparison.Ordinal))
                    .SelectMany(x => x.Value.Materials.Select(m => m.Id))
                    .Concat(content.Tiers.Where(x => x.Key.StartsWith(group + ":", StringComparison.Ordinal)).SelectMany(x => x.Value.Materials.Select(m => m.Id)))
                    .Concat(equipment.Transitions.Where(x => equipment.Equipment[x.Key].Group == group).SelectMany(x => x.Value.Materials.Select(m => m.Id)))
                    .Concat(types.Rules.Values.Select(x => x.MaterialId))
                    .Concat(content.Fragments.Where(x => x.Value == group).Select(x => x.Key))
                    .Concat(content.LevelMaterials.Keys.Where(x => x.StartsWith("3:1:", StringComparison.Ordinal)).Select(x => int.Parse(x.Split(':')[2])))
                    .Distinct();
                foreach (var itemId in materialIds)
                {
                    var item = index.Items.Single(x => x.ItemId == itemId);
                    // Finite-cap books/kits need only a small number of stacks.
                    // A million finite-cap items would bloat the test database
                    // and make fixture creation needlessly quadratic.
                    var quantity = item.MaxStack == 999 ? 1_000_000 : checked(item.MaxStack * 2);
                    InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack, quantity);
                }
                if (heroClosure)
                {
                    foreach (var item in index.Items.Where(x => PotentialTicketAction.ForItemType(x.ItemType)?.Band == tier - 1
                        || HeroPromotionTicketService.Handles(x.ItemType) && x.UseValue == tier))
                        InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack, 2);
                }
                else if (name == "first-potential") SeedIso8(account, iso8);
                return new JsonObject();
            });
            scenarios.Add(new(id, name, tier, level, pg, rank, form.Id));
        }
        if (closureContent is not null)
        {
            var extra = await HeroClosureFixture.CreateAsync(accounts, content, closureContent, basic, equipment, types, index);
            scenarios.Add(extra);
        }
        if (uniforms)
        {
            var rules = UniformContent.Load(Path.Combine(contentDirectory, "uniform-content.json"), content);
            scenarios.Add(await UniformFixture.CreateAsync(accounts, content, basic, rules, index));
        }
        if (uru)
        {
            var rules = UruContent.Load(Path.Combine(contentDirectory, "uru-content.json"), equipment, index);
            scenarios.Add(await UruFixture.CreateAsync(accounts, rules, index));
        }
        if (artifact)
        {
            var rules = ArtifactContent.Load(Path.Combine(contentDirectory, "artifact-content.json"), index);
            var weights = ArtifactPrimaryWeights.Load(Path.Combine(contentDirectory, "artifact-primary-weights.json"), rules);
            scenarios.Add(await ArtifactFixture.CreateAsync(accounts, rules, index, weights));
        }
        if (specialEquipment)
        {
            var rules = SpecialEquipmentContent.Load(Path.Combine(contentDirectory, "special-equipment-content.json"), index);
            scenarios.Add(await SpecialEquipmentFixture.CreateAsync(accounts, rules, index));
        }
        if (comicCards)
        {
            var rules = ComicCardContent.Load(Path.Combine(contentDirectory, "comic-card-content.json.gz"), index);
            scenarios.Add(await ComicCardFixture.CreateAsync(accounts, rules));
        }
        if (accountProgression)
        {
            var swords = SwordContent.Load(Path.Combine(contentDirectory, "sword-content.json"), index);
            var emblems = EmblemContent.Load(Path.Combine(contentDirectory, "emblem-content.json.gz"), index);
            var jarvis = JarvisContent.Load(Path.Combine(contentDirectory, "jarvis-content.json.gz"), index);
            scenarios.Add(await AccountProgressionFixture.CreateAsync(accounts, swords, emblems, jarvis, index));
        }
        if (mailboxAgent)
        {
            await accounts.CreateAsync("[DEV ONLY] agent-rank-peer");
            scenarios.Add(await MailboxAgentFixture.CreateAsync(accounts, contentDirectory, index));
        }
        if (squadCrafting)
            scenarios.Add(await SquadCraftingFixture.CreateAsync(accounts, contentDirectory, content, basic, index));
        if (shop)
            scenarios.Add(await ShopFixture.CreateAsync(accounts, index));
        if (challenge)
        {
            var war = WarContent.Load(Path.Combine(contentDirectory, "war-content.json.gz"), index.ClientVersion, index.Source.BundleSha256);
            var cinematic = CinematicBattleContent.Load(Path.Combine(contentDirectory, "cinematic-content.json.gz"), index);
            var shadowland = ShadowlandContent.Load(Path.Combine(contentDirectory, "shadowland-content.json.gz"), index);
            var zombie = ZombieRules.Load(Path.Combine(contentDirectory, "zombie-survival-content.json.gz"), index);
            var entryStages = new[] { cinematic.UnlockStage, war.HiddenStory.UnlockStage, 540405 };
            scenarios.Add(await ChallengeFixture.CreateAsync(accounts, content, basic, equipment,
                entryStages.Append(zombie.UnlockStage), shadowland.LastRegularFloor));
            var standard = await ChallengeFixture.CreateAsync(accounts, content, basic, equipment, entryStages, 0);
            scenarios.Add(standard);
            selectedChallenge = standard.AccountId;
            var first = shadowland.Regular[1].Stages[0];
            var second = shadowland.Regular[2].Stages[0];
            scenarios.Add(await ChallengeFixture.CreateAsync(accounts, content, basic, equipment, entryStages, 0,
                [new(1, first.Id, first.Step, [1, 2, 3]), new(2, second.Id, second.Step, [4, 5])]));
        }
        var hasModuleFixture = heroClosure || uniforms || uru || artifact || specialEquipment || comicCards || accountProgression ||
            mailboxAgent || squadCrafting || shop || challenge;
        await accounts.SelectAsync(selectedChallenge ?? (hasModuleFixture ? scenarios[^1] : scenarios[0]).AccountId);
        // Do not carry preparation sessions into an interactive client run.
        await using (var db = factory.CreateDbContext())
        {
            await db.Sessions.ExecuteDeleteAsync();
            db.AdministrationEvents.Add(new AdministrationEvent { AccountId = 0, Operation = "development.fixture.create",
                Details = "Artificial prerequisites and inventory in isolated test directory only.", CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
            await db.SaveChangesAsync();
            await BackupAsync(db, Path.Combine(directory, Snapshot));
        }
        var manifest = new DevelopmentManifest(Kind, 1, directory, Hash(Path.Combine(directory, Snapshot)), content.BundleSha256,
            hasModuleFixture
                ? "TEST ONLY: synthetic heroes, items and stage prerequisites. Not natural gameplay evidence; never merge into player saves."
                : "TEST ONLY: artificial search points and stage prerequisites. Not natural gameplay evidence; never merge into player saves.", scenarios);
        await File.WriteAllTextAsync(Path.Combine(directory, Marker), JsonSerializer.Serialize(manifest, JsonSerializerOptions.Web));
        return manifest;
    }

    private static void SeedIso8(Account account, JsonObject iso8)
    {
        // Artificial items only in a newly created development database. No
        // production grant path, natural drop, or player-save edits are implied.
        CurrencyChanges.Add(account, "gcashFree", 2000);
        var rows = new (int Id, int Count, int Level)[]
        {
            (20005001, 1, 0), (20005001, 1, 5), (20006001, 1, 5),
            (20106001, 1, 0), (20706001, 1, 5), (7106, 80, 0), (3361, 2, 0),
            // Pre-awakened +4 target for the separate quick regression;
            // the +5 chaotic row above is six-star ordinary enhancement.
            (20010001, 1, 0)
        };
        foreach (var (id, count, level) in rows)
        {
            var row = iso8["items"]![id.ToString()]!;
            var changes = InventoryChanges.Add(account, id, (int)row["item_type"]!, (int)row["max_stack"]!, count);
            var options = row["option_groups"]!.AsArray().Select(group =>
            {
                var groupId = (int)group!;
                var choice = iso8["random_options"]![groupId.ToString()]![0]!;
                return $"{groupId}-{(int)choice["ability_id"]!}-{(int)choice["minimum"]!}";
            });
            foreach (var item in changes)
            {
                var state = JsonNode.Parse(item.DetailsJson)!.AsObject();
                state["enLv"] = level; state["opt"] = string.Join(',', options);
                item.DetailsJson = state.ToJsonString();
            }
        }
    }

    public static async Task<object> InspectAsync(string directory)
    {
        var manifest = ReadManifest(directory);
        await using var db = new GameDbContext(DatabaseOptions(manifest.Directory, readOnly: true));
        var accounts = await db.Accounts.AsNoTracking().Include(x => x.Characters).Include(x => x.Progress).ToListAsync();
        return new { manifest, accounts = accounts.Select(x => new { x.Id, x.Label, x.Generation,
            scenario = x.Progress.SingleOrDefault(p => p.Name == "developmentScenario")?.ValueJson,
            heroes = x.Characters.Select(h => new { h.CharacterId, h.Level, h.Experience, state = JsonNode.Parse(h.DetailsJson) }) }) };
    }

    public static async Task<object> RestoreAsync(string directory)
    {
        var manifest = ReadManifest(directory);
        using var lease = Lease(manifest.Directory);
        var snapshot = Path.Combine(manifest.Directory, Snapshot);
        if ((File.GetAttributes(snapshot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Restore does not follow a linked snapshot.");
        if (Hash(snapshot) != manifest.SnapshotSha256) throw new InvalidDataException("Initial snapshot hash changed; restore refused.");
        await using var target = new SqliteConnection(ConnectionString(manifest.Directory));
        await target.OpenAsync();
        // Verify no live game writer. Caller must stop the test server; use an
        // exclusive lock and busy_timeout=0 rather than guessing from PID files.
        await using (var lockCommand = target.CreateCommand())
        {
            lockCommand.CommandText = "PRAGMA busy_timeout=0; PRAGMA locking_mode=EXCLUSIVE; BEGIN EXCLUSIVE; COMMIT;";
            await lockCommand.ExecuteNonQueryAsync();
        }
        var backupPath = Path.Combine(manifest.Directory, $"before-restore-{Guid.NewGuid():N}.db");
        using (var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backupPath, Pooling = false }.ToString()))
        { backup.Open(); target.BackupDatabase(backup); }
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = snapshot, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        source.Open(); source.BackupDatabase(target);
        return new { restored = manifest.Directory, previousSaveBackup = backupPath, snapshotSha256 = manifest.SnapshotSha256 };
    }

    private static DevelopmentManifest ReadManifest(string directory)
    {
        directory = Path.GetFullPath(directory);
        var manifest = JsonSerializer.Deserialize<DevelopmentManifest>(File.ReadAllText(Path.Combine(directory, Marker)), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Development marker is missing.");
        if (manifest.Kind != Kind || manifest.Version != 1
            || !string.Equals(directory, Path.GetFullPath(manifest.Directory), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Not this tool's development directory; no player data was modified.");
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(Path.Combine(directory, "mff.db")) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Development restore does not follow linked directories or database files.");
        return manifest;
    }
    private static FileStream Lease(string directory) => new(Path.Combine(directory, ".development-tool.lock"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static string ConnectionString(string directory, bool readOnly = false) => new SqliteConnectionStringBuilder
    { DataSource = Path.Combine(directory, "mff.db"), Pooling = false, ForeignKeys = true,
        Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite }.ToString();
    private static DbContextOptions<GameDbContext> DatabaseOptions(string directory, bool readOnly = false) =>
        new DbContextOptionsBuilder<GameDbContext>().UseSqlite(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(directory, "mff.db"), Pooling = false, ForeignKeys = true,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate }.ToString()).Options;
    private static async Task BackupAsync(GameDbContext db, string path)
    {
        await db.Database.OpenConnectionAsync();
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        destination.Open(); ((SqliteConnection)db.Database.GetDbConnection()).BackupDatabase(destination);
    }
    private sealed class Contexts(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
    { public GameDbContext CreateDbContext() => new(options); }
}
