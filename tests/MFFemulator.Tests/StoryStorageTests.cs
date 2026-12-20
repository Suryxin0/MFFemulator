using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MFFemulator.Tests;

public sealed class StoryStorageTests : IAsyncLifetime
{
    private const string OldSchema = "20261212082926_GameSessions";
    private readonly string directory = Path.Combine(Path.GetTempPath(), "mff-storage-tests", Guid.NewGuid().ToString("N"));
    private readonly StorageInterceptor interceptor = new();
    private ContextFactory contexts = null!;
    private AccountAdministration accounts = null!;
    private AccountSession session = null!;
    private string DatabasePath => Path.Combine(directory, "mff.db");
    private string Backups => Path.Combine(directory, "backups");
    private static string ContentPath(string name) => Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", name);
    private static AccountTemplate Template => StarterTemplateLoader.Load(ContentPath("starter-template.json"));
    private static ContextFactory Factory(string path, params IInterceptor[] interceptors) => new(
        new DbContextOptionsBuilder<GameDbContext>().UseSqlite($"Data Source={path};Pooling=False;Foreign Keys=True")
            .AddInterceptors(interceptors).Options);
    private StoryService Service(AccountAdministration store) => new(store,
        StoryContent.Load(ContentPath("story-content.json")), (_, max) => max - 1,
        HeroGrowthContent.Load(ContentPath("hero-growth-content.json")));
    private static Dictionary<string, string> Start(string key) => new()
        { ["stageID"] = "490101", ["heroes"] = "MywxLDc=", ["cKey"] = key };
    private static Dictionary<string, string> Finish(string key) => new()
        { ["stageID"] = "490101", ["gameKey"] = key, ["finished"] = "1", ["aliveCnt"] = "3" };
    private static string Signature(string key) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"490101:MywxLDc=:{key}")));

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        contexts = Factory(DatabasePath, interceptor);
        await using var db = contexts.CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(OldSchema);
        db.ServerStates.Add(new ServerState());
        await db.SaveChangesAsync();
        accounts = new(contexts, Template, TimeProvider.System, Backups);
        var id = await accounts.CreateAsync("Legacy A");
        var account = await db.Accounts.SingleAsync(x => x.Id == id);
        account.Generation = 3;
        await db.SaveChangesAsync();
        session = await accounts.OpenSelectedSessionAsync();
        db.Progress.Add(new AccountProgress { AccountId = id, Name = "story", ValueJson = Legacy().ToJsonString() });
        await db.SaveChangesAsync();
    }

    private static JsonObject Legacy()
    {
        var state = new JsonObject { ["themeInfo"] = StoryContent.Load(ContentPath("story-content.json")).Info["themeInfo"]!.DeepClone(),
            ["unknownRoot"] = new JsonObject { ["nullable"] = null, ["list"] = new JsonArray(4, 5) } };
        state["themeInfo"]![0]!["normalInfo"]!["firstReward"]!.AsArray().Add(490101);
        var runs = new JsonObject();
        foreach (var (key, cleared) in new (string, bool?)[] { ("1001", true), ("1002", false), ("1003", null) })
        {
            runs[key] = new JsonObject { ["stageID"] = 490101, ["heroes"] = new JsonArray(3, 1, 7),
                ["start"] = new JsonObject { ["err"] = 0, ["now"] = 123, ["desc"] = new JsonObject { ["gameKey"] = int.Parse(key) } },
                ["finish"] = cleared is null ? null : new JsonObject { ["err"] = 0, ["now"] = 124,
                    ["desc"] = new JsonObject { ["Hero"] = cleared.Value ? new JsonArray(new JsonObject { ["gid"] = 3 }) : new JsonArray() } },
                ["extension"] = new JsonObject { ["nullable"] = null, ["text"] = "keep", ["array"] = new JsonArray(1, 2) } };
        }
        state["runs"] = runs;
        state["starts"] = new JsonObject { [Signature("old-complete")] = "1001", [Signature("alias")] = "1001",
            [Signature("old-lost")] = "1002", [Signature("old-pending")] = "1003" };
        return state;
    }

    [Fact]
    public async Task SchemaOnlyUpgradeBacksUpOriginalTablesAndDoesNotCopyAgain()
    {
        await using var db = contexts.CreateDbContext();
        await db.Progress.Where(x => x.Name == "story").ExecuteDeleteAsync();
        var original = await Snapshot();
        var upgrade = new UpgradeSession(db, Backups);
        await upgrade.ApplySchemaAsync();
        Assert.NotNull(upgrade.BackupPath);
        Assert.Equal(original, await Snapshot(Factory(upgrade.BackupPath)));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        await new UpgradeSession(db, Backups).ApplySchemaAsync();
        Assert.Single(Directory.GetFiles(Backups, "*.db"));
    }

    [Fact]
    public async Task ZombieSeasonMigrationKeepsPhase38SaveAndItsRestorableRecoveryPoint()
    {
        const string phase38 = "20261216143836_NormalizeLegacyGrowthReceipts";
        await using var db = contexts.CreateDbContext();
        await db.Progress.Where(row => row.Name == "story").ExecuteDeleteAsync();
        await db.GetService<IMigrator>().MigrateAsync(phase38);
        db.Progress.Add(new AccountProgress { AccountId = session.AccountId, Name = "unknown-phase38-value", ValueJson = "{\"extra\":null}" });
        await db.SaveChangesAsync();
        var before = await Snapshot();
        var upgrade = new UpgradeSession(db, Backups);
        await upgrade.ApplySchemaAsync();
        Assert.Equal(before, await Snapshot(Factory(upgrade.BackupPath!)));
        Assert.Empty(await db.ZombieStandings.AsNoTracking().ToArrayAsync());
        Assert.Equal("{\"extra\":null}", (await db.Progress.AsNoTracking()
            .SingleAsync(row => row.Name == "unknown-phase38-value")).ValueJson);
        Assert.Equal(3, await db.Accounts.Select(row => row.Generation).SingleAsync());
        var check = await Snapshot();
        await new UpgradeSession(db, Backups).ApplySchemaAsync();
        Assert.Equal(check, await Snapshot());
        Assert.Single(Directory.GetFiles(Backups, "*.db"));
    }

    [Fact]
    public async Task FailedBackupPreventsSchemaWritesAndWriterLeaseIsExclusive()
    {
        using var lease = UpgradeSession.AcquireWriter(directory);
        Assert.Throws<IOException>(() => { using var second = UpgradeSession.AcquireWriter(directory); });
        var before = await Snapshot();
        await using var db = contexts.CreateDbContext();
        var upgrade = new UpgradeSession(db, DatabasePath);
        await Assert.ThrowsAnyAsync<IOException>(() => upgrade.ApplySchemaAsync());
        Assert.Null(upgrade.BackupPath);
        Assert.Equal(before, await Snapshot());
    }

    [Fact]
    public async Task SocialTablesUpgradeKeepsPhase40AccountArchiveAndReceiptsInRecoveryPoint()
    {
        const string phase40 = "20261220091646_ZombieSeasonStandings";
        const string archive = """{"pieces":{"10190002":2},"points":{"10190000":2},"unknown":[null,42]}""";
        const string receipt = """{"err":0,"desc":{"extra":null}}""";
        await using var db = contexts.CreateDbContext();
        await db.Progress.Where(row => row.Name == "story").ExecuteDeleteAsync();
        await db.GetService<IMigrator>().MigrateAsync(phase40);
        db.Progress.Add(new AccountProgress { AccountId = session.AccountId, Name = "stageCollection", ValueJson = archive });
        db.HeroGrowthReceipts.Add(new HeroGrowthReceipt { AccountId = session.AccountId, Generation = session.Generation,
            RequestKey = "stageCollection:claim:prior", ValueJson = receipt });
        await db.SaveChangesAsync();
        var original = await Snapshot();

        var upgrade = new UpgradeSession(db, Backups);
        await upgrade.ApplySchemaAsync();
        var backup = Assert.Single(Directory.GetFiles(Backups, "*.db"));
        Assert.Equal(backup, upgrade.BackupPath);
        Assert.Empty(Directory.GetFiles(Backups, "*.partial"));
        Assert.Equal(original, await Snapshot(Factory(backup)));
        Assert.Empty(await db.Alliances.ToArrayAsync());
        Assert.Empty(await db.AllianceMemberships.ToArrayAsync());
        Assert.Empty(await db.AllianceDominationRegistrations.ToArrayAsync());
        Assert.Empty(await db.Friendships.ToArrayAsync());
        Assert.Equal(archive, (await db.Progress.SingleAsync(row => row.Name == "stageCollection")).ValueJson);
        Assert.Equal(receipt, (await db.HeroGrowthReceipts.SingleAsync()).ValueJson);

        var restoredPath = Path.Combine(directory, "restored.db");
        File.Copy(backup, restoredPath);
        var restoredFactory = Factory(restoredPath);
        Assert.Equal(original, await Snapshot(restoredFactory));
        await using var restored = restoredFactory.CreateDbContext();
        Assert.Equal(phase40, (await restored.Database.GetAppliedMigrationsAsync()).Last());
        var restoredBackupDirectory = Path.Combine(directory, "restored-backups");
        await new UpgradeSession(restored, restoredBackupDirectory).ApplySchemaAsync();
        await new UpgradeSession(restored, restoredBackupDirectory).ApplySchemaAsync();
        Assert.Single(Directory.GetFiles(restoredBackupDirectory, "*.db"));
        Assert.Equal(await Snapshot(), await Snapshot(restoredFactory));
    }

    [Fact]
    public async Task LateFailureRestoresWholePreUpgradeDatabaseThenReplaysExactlyOnce()
    {
        await using (var seed = contexts.CreateDbContext())
        {
            foreach (var (key, value) in new[] {
                ("mailboxMessages", "[]"), ("termServiceList", """[{"abilityID":11104,"ext":null}]"""),
                ("heroGrowthReceipts", """{"old":{"operation":"tier","extra":42}}""") })
                seed.Progress.Add(new AccountProgress { AccountId = session.AccountId, Name = key, ValueJson = value });
            foreach (var serial in new[] { 99000, 99001, 99002 })
                seed.Items.Add(new AccountItem { AccountId = session.AccountId, InstanceId = serial,
                    ItemId = serial == 99000 ? 13010 : 10199001, ItemType = serial == 99000 ? 300 : 101,
                    Quantity = 1, DetailsJson = "{}" });
            await seed.SaveChangesAsync();
            await seed.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER stop_story BEFORE UPDATE OF ValueJson ON Progress
                WHEN NEW.Name='story' BEGIN SELECT RAISE(ABORT,'injected story write failure'); END;
                """);
        }
        var original = await Snapshot();
        await using (var failed = new Server(directory))
            await Assert.ThrowsAsync<DbUpdateException>(() => Task.Run(() => { using var client = failed.CreateClient(); }));
        var path = Assert.Single(Directory.GetFiles(Backups, "*.db"));
        Assert.Equal(original, await Snapshot(Factory(path)));
        await using (var partial = contexts.CreateDbContext())
        {
            Assert.Empty(await partial.Database.GetPendingMigrationsAsync());
            Assert.Equal(2, (await partial.Items.SingleAsync(x => x.InstanceId == 99001)).Quantity);
            Assert.False(await partial.Items.AnyAsync(x => x.InstanceId == 99000));
        }
        SqliteConnection.ClearAllPools();
        using (var source = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False"))
        using (var target = new SqliteConnection($"Data Source={DatabasePath};Pooling=False"))
        {
            source.Open();
            target.Open();
            source.BackupDatabase(target);
        }
        Assert.Equal(original, await Snapshot());
        await using (var restored = contexts.CreateDbContext())
        {
            Assert.Equal(OldSchema, (await restored.Database.GetAppliedMigrationsAsync()).Last());
            await restored.Database.ExecuteSqlRawAsync("DROP TRIGGER stop_story");
        }
        string? after = null;
        for (var i = 0; i < 2; i++)
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            Assert.True((await client.GetAsync("/health")).IsSuccessStatusCode);
            await using var db = contexts.CreateDbContext();
            Assert.Equal(3, await db.StoryRuns.CountAsync());
            Assert.Equal(4, await db.StoryStarts.CountAsync());
            Assert.Equal(2, (await db.Items.SingleAsync(x => x.InstanceId == 99001)).Quantity);
            Assert.Contains("42", (await db.HeroGrowthReceipts.SingleAsync()).ValueJson);
            Assert.Single(JsonNode.Parse((await db.Progress.SingleAsync(x => x.Name == "mailboxMessages")).ValueJson)!.AsArray());
            var snapshot = await Snapshot();
            if (after is not null) Assert.Equal(after, snapshot);
            after = snapshot;
        }
        Assert.Equal(2, Directory.GetFiles(Backups, "*.db").Length);
        Assert.Equal(original, await Snapshot(Factory(path)));
    }

    private async Task<StoryRunMigrationResult> Upgrade()
    {
        await using var db = contexts.CreateDbContext();
        await db.Database.MigrateAsync();
        return await StoryRunMigration.MigrateLegacyAsync(db, Backups);
    }
    private async Task<JsonObject> Story()
    {
        await using var db = contexts.CreateDbContext();
        return JsonNode.Parse((await db.Progress.SingleAsync(x => x.AccountId == session.AccountId && x.Name == "story")).ValueJson)!.AsObject();
    }
    private async Task<string> Snapshot(ContextFactory? source = null)
    {
        await using var db = (source ?? contexts).CreateDbContext();
        await db.Database.OpenConnectionAsync();
        var connection = db.Database.GetDbConnection();
        using var list = connection.CreateCommand();
        list.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        var tables = new List<string>();
        await using (var reader = await list.ExecuteReaderAsync())
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        var result = new SortedDictionary<string, string[]>();
        foreach (var table in tables)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table.Replace("\"", "\"\"")}\"";
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add(JsonSerializer.Serialize(values.Select(x => x is DBNull ? null : x)));
            }
            result[table] = rows.Order(StringComparer.Ordinal).ToArray();
        }
        return JsonSerializer.Serialize(result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldSchemaUpgradePreservesStateReceiptsUnknownFieldsAndBackup(bool missingStageProgress)
    {
        if (missingStageProgress)
        {
            await using var db = contexts.CreateDbContext();
            await db.Progress.Where(x => x.AccountId == session.AccountId && x.Name == "stagePlayInfo").ExecuteDeleteAsync();
        }
        await using (var db = contexts.CreateDbContext()) await db.Database.MigrateAsync();
        var before = await Snapshot();
        var result = await Upgrade();
        Assert.Equal((1, 3, 4), (result.Accounts, result.Runs, result.Starts));
        Assert.True(File.Exists(result.BackupPath));
        Assert.Equal(before, await Snapshot(Factory(result.BackupPath!)));
        var state = await Story();
        var expected = Legacy(); expected.Remove("runs"); expected.Remove("starts");
        Assert.True(JsonNode.DeepEquals(expected, state));
        await using (var db = contexts.CreateDbContext())
        {
            Assert.All(await db.StoryRuns.ToListAsync(), x =>
            {
                Assert.Equal(session.AccountId, x.AccountId);
                Assert.Equal(3, x.Generation);
                Assert.True(JsonNode.DeepEquals(Legacy()["runs"]![x.GameKey], JsonNode.Parse(x.ValueJson)));
            });
            Assert.Equal(4, await db.StoryStarts.CountAsync());
            if (missingStageProgress)
            {
                var storedStage = await db.Progress.SingleAsync(x => x.AccountId == session.AccountId && x.Name == "stagePlayInfo");
                Assert.Equal(new[] { "stageClearInfo" }, JsonNode.Parse(storedStage.ValueJson)!.AsObject().Select(x => x.Key));
            }
        }
        Assert.Equal(session, await accounts.ResolveSessionAsync(session.Token));
        var saved = Assert.IsType<Account>(await accounts.LoadGameAccountAsync(session));
        var clear = Assert.Single(JsonNode.Parse(saved.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson)!["stageClearInfo"]!.AsArray());
        Assert.Equal(1, (int)clear!["cc"]!);
        Assert.Equal(0, (int)clear["br"]!);
        var unchangedTablesBefore = JsonNode.Parse(before)!.AsObject();
        var unchangedTablesAfter = JsonNode.Parse(await Snapshot())!.AsObject();
        foreach (var table in new[] { "Progress", "StoryRuns", "StoryStarts" })
        {
            unchangedTablesBefore.Remove(table);
            unchangedTablesAfter.Remove(table);
        }
        Assert.True(JsonNode.DeepEquals(unchangedTablesBefore, unchangedTablesAfter));
        Assert.Equal(new StoryRunMigrationResult(0, 0, 0, null), await Upgrade());
        Assert.Single(Directory.GetFiles(Backups));
        var service = Service(accounts);
        foreach (var key in new[] { "old-complete", "alias", "old-lost", "old-pending" })
        {
            var runKey = Legacy()["starts"]![Signature(key)]!.GetValue<string>();
            Assert.True(JsonNode.DeepEquals(Legacy()["runs"]![runKey]!["start"],
                await service.HandleAsync(session, "StartStory", Start(key))));
        }
        foreach (var key in new[] { "1001", "1002" })
            Assert.True(JsonNode.DeepEquals(Legacy()["runs"]![key]!["finish"],
                await service.HandleAsync(session, "FinishStory", Finish(key))));
        // Gameplay updates UpdatedAt even for replay. Compare resource ownership explicitly.
        var replayed = Assert.IsType<Account>(await accounts.LoadGameAccountAsync(session));
        Assert.Equal(saved.Balances.Select(x => (x.Resource, x.Amount)).Order(), replayed.Balances.Select(x => (x.Resource, x.Amount)).Order());
        Assert.Equal(saved.Items.Select(x => (x.InstanceId, x.Quantity)).Order(), replayed.Items.Select(x => (x.InstanceId, x.Quantity)).Order());
        Assert.Equal(saved.Characters.Select(x => (x.CharacterId, x.DetailsJson)).Order(), replayed.Characters.Select(x => (x.CharacterId, x.DetailsJson)).Order());
        var pending = Assert.IsType<JsonObject>(await service.HandleAsync(session, "FinishStory", Finish("1003")));
        Assert.True(JsonNode.DeepEquals(pending, await service.HandleAsync(session, "FinishStory", Finish("1003"))));
        Assert.Equal(before, await Snapshot(Factory(result.BackupPath!))); // Backup is immutable.
    }

    [Theory]
    [InlineData("first-save")]
    [InlineData("second-save")]
    [InlineData("backup")]
    [InlineData("orphan-start")]
    [InlineData("run-conflict")]
    [InlineData("start-conflict")]
    public async Task MigrationFailureLeavesOriginalDatabaseIntact(string fault)
    {
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            if (fault == "orphan-start")
            {
                var row = await db.Progress.SingleAsync(x => x.AccountId == session.AccountId && x.Name == "story");
                var state = JsonNode.Parse(row.ValueJson)!;
                state["starts"]!["orphan"] = "missing";
                row.ValueJson = state.ToJsonString();
            }
            if (fault is "run-conflict" or "start-conflict")
            {
                db.StoryRuns.Add(new StoryRun { AccountId = session.AccountId, Generation = 3, GameKey = "1002",
                    StageId = 490101, ValueJson = Legacy()["runs"]!["1002"]!.ToJsonString() });
                if (fault == "run-conflict")
                    db.StoryRuns.Add(new StoryRun { AccountId = session.AccountId, Generation = 3, GameKey = "1001", StageId = 490101, ValueJson = "{}" });
                else db.StoryStarts.Add(new StoryStartReceipt { AccountId = session.AccountId, Generation = 3,
                    RequestKey = Signature("old-complete"), GameKey = "1002" });
            }
            await db.SaveChangesAsync();
        }
        if (fault == "backup") await File.WriteAllTextAsync(Backups, "block directory creation");
        var before = await Snapshot();
        interceptor.SavesUntilFailure = fault switch { "first-save" => 1, "second-save" => 2, _ => 0 };
        if (fault == "backup") await Assert.ThrowsAsync<IOException>(() => Upgrade());
        else if (fault is "first-save" or "second-save")
            await Assert.ThrowsAsync<InvalidOperationException>(() => Upgrade());
        else await Assert.ThrowsAsync<InvalidDataException>(() => Upgrade());
        Assert.Equal(before, await Snapshot());
        if (fault is "first-save" or "second-save")
        {
            Assert.Equal(before, await Snapshot(Factory(Assert.Single(Directory.GetFiles(Backups)))));
            Assert.Equal(3, (await Upgrade()).Runs);
        }
    }

    [Fact]
    public async Task DownAndUpRoundTripPreservesNullsAndAllReceipts()
    {
        await Upgrade();
        await using (var db = contexts.CreateDbContext()) await db.GetService<IMigrator>().MigrateAsync(OldSchema);
        Assert.True(JsonNode.DeepEquals(Legacy(), await Story()));
        Assert.Equal(3, (await Upgrade()).Runs);
        await using var reopened = contexts.CreateDbContext();
        foreach (var run in await reopened.StoryRuns.ToListAsync())
            Assert.True(JsonNode.DeepEquals(Legacy()["runs"]![run.GameKey], JsonNode.Parse(run.ValueJson)));
        Assert.Equal(4, await reopened.StoryStarts.CountAsync());
    }

    [Fact]
    public async Task DownBeforeDataConversionPreservesLegacyJson()
    {
        await using var db = contexts.CreateDbContext();
        await db.Database.MigrateAsync();
        await db.GetService<IMigrator>().MigrateAsync(OldSchema);
        Assert.True(JsonNode.DeepEquals(Legacy(), await Story()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ResetRollsBackDeletesThenResetsOnlyTargetAndBackupRestoresReceipts(int failedSave)
    {
        await Upgrade();
        var b = await accounts.CreateAsync("B");
        await accounts.SelectAsync(b);
        var other = await accounts.OpenSelectedSessionAsync();
        var service = Service(accounts);
        var bStart = Assert.IsType<JsonObject>(await service.HandleAsync(other, "StartStory", Start("other")));
        var before = await Snapshot();
        interceptor.SavesUntilFailure = failedSave;
        await Assert.ThrowsAsync<InvalidOperationException>(() => accounts.ResetAsync(session.AccountId));
        Assert.Equal(before, await Snapshot());
        var backup = await accounts.ResetAsync(session.AccountId);
        Assert.Equal(before, await Snapshot(Factory(backup)));
        await using (var db = contexts.CreateDbContext())
        {
            Assert.False(await db.StoryRuns.AnyAsync(x => x.AccountId == session.AccountId));
            Assert.False(await db.StoryStarts.AnyAsync(x => x.AccountId == session.AccountId));
            Assert.Single(await db.StoryRuns.Where(x => x.AccountId == b).ToListAsync());
            Assert.Single(await db.StoryStarts.Where(x => x.AccountId == b).ToListAsync());
        }
        Assert.Null(await service.HandleAsync(session, "StartStory", Start("stale")));
        Assert.NotNull(await service.HandleAsync(other, "FinishStory", Finish(bStart["desc"]!["gameKey"]!.ToString())));
        var restoredPath = Path.Combine(directory, "restored.db");
        File.Copy(backup, restoredPath);
        using var restored = new AccountAdministration(Factory(restoredPath), Template, TimeProvider.System, Backups);
        Assert.True(JsonNode.DeepEquals(Legacy()["runs"]!["1001"]!["finish"],
            await Service(restored).HandleAsync(session, "FinishStory", Finish("1001"))));
    }

    [Fact]
    public async Task StartupUpgradesOldDatabaseBeforeServingAndReplaysEncryptedReceipt()
    {
        string packetKey;
        await using (var db = contexts.CreateDbContext())
            packetKey = (await db.Sessions.SingleAsync(x => x.Token == session.Token)).PacketKey;
        await using var server = new Server(directory);
        using var client = server.CreateClient();
        using var health = await client.GetAsync("/health");
        health.EnsureSuccessStatusCode();
        Assert.False((await Story()).ContainsKey("runs"));
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest("FinishStory?stageID=490101&gameKey=1001&finished=1&aliveCnt=3", packetKey, session.Token)), "bin");
        using var response = await client.PostAsync("/NM/FF", form);
        response.EnsureSuccessStatusCode();
        var actual = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), packetKey, false));
        Assert.True(JsonNode.DeepEquals(Legacy()["runs"]!["1001"]!["finish"], actual));
        Assert.Single(Directory.GetFiles(Backups));
    }

    [Fact]
    public async Task HistoryDoesNotGrowHotStoryJsonOrLoadDuringLogin()
    {
        await Upgrade();
        var service = Service(accounts);
        await service.HandleAsync(session, "FinishStory", Finish("1003"));
        var before = (await Story()).ToJsonString();
        for (var i = 0; i < 40; i++)
        {
            var start = Assert.IsType<JsonObject>(await service.HandleAsync(session, "StartStory", Start($"history-{i}")));
            await service.HandleAsync(session, "FinishStory", Finish(start["desc"]!["gameKey"]!.ToString()));
        }
        Assert.Equal(before, (await Story()).ToJsonString());
        await using (var db = contexts.CreateDbContext()) Assert.Equal(43, await db.StoryRuns.CountAsync());
        interceptor.Reads.Clear();
        var account = Assert.IsType<Account>(await accounts.LoadGameAccountAsync(session));
        new MFFemulator.Server.Protocol.AccountResponses(new MFFemulator.Server.Protocol.StartupResponses(ContentPath("startup-responses.json")))
            .Project("Login", account, 123);
        Assert.NotEmpty(interceptor.Reads);
        Assert.DoesNotContain(interceptor.Reads, x => x.Contains("StoryRuns", StringComparison.Ordinal) || x.Contains("StoryStarts", StringComparison.Ordinal));
    }

    public Task DisposeAsync()
    {
        accounts.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(directory, true);
        return Task.CompletedTask;
    }
    private sealed class ContextFactory(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
    {
        public GameDbContext CreateDbContext() => new(options);
    }
    private sealed class Server(string dataDirectory) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", dataDirectory);
    }
    private sealed class StorageInterceptor : DbCommandInterceptor, ISaveChangesInterceptor
    {
        public int SavesUntilFailure { get; set; }
        public List<string> Reads { get; } = [];
        ValueTask<InterceptionResult<int>> ISaveChangesInterceptor.SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken)
        {
            if (SavesUntilFailure > 0 && --SavesUntilFailure == 0) throw new InvalidOperationException("Injected storage failure.");
            return ValueTask.FromResult(result);
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Reads.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
