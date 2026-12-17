using System.Text.Json.Nodes;
using MFFemulator.DevTools;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Tests;

public sealed class DevelopmentScenarioTests
{
    private static string Content => Path.Combine(AppContext.BaseDirectory, "content", "12.4.1");

    [Fact]
    public async Task AllThreeScenariosAreIsolatedUsableAndRestorableWithoutRetainingSessions()
    {
        var root = Path.Combine(Path.GetTempPath(), "mff-development", Guid.NewGuid().ToString("N"));
        try
        {
            var manifest = await DevelopmentScenarios.CreateAsync(root, Content);
            Assert.Equal(3, manifest.Scenarios.Count);
            var factory = new Factory(root);
            using var accounts = new AccountAdministration(factory, StarterTemplateLoader.Load(Path.Combine(Content, "starter-template.json")),
                TimeProvider.System, Path.Combine(root, "backups"));
            var service = new HigherGrowthService(accounts, HigherGrowthContent.Load(Path.Combine(Content, "higher-growth-content.json")),
                EquipmentContent.Load(Path.Combine(Content, "equipment-content.json")), HeroGrowthContent.Load(Path.Combine(Content, "hero-growth-content.json")));
            var sessions = new List<AccountSession>();
            foreach (var scenario in manifest.Scenarios)
            {
                await accounts.SelectAsync(scenario.AccountId);
                var session = await accounts.OpenSelectedSessionAsync(); sessions.Add(session);
                var state = (await accounts.LoadGameAccountAsync(session))!;
                Assert.StartsWith("[DEV ONLY]", state.Label);
                Assert.True((bool)JsonNode.Parse(state.Progress.Single(x => x.Name == "developmentScenario").ValueJson)!["synthetic"]!);
                var login = new AccountResponses(new StartupResponses(Path.Combine(Content, "startup-responses.json")))
                    .Project("Login", state, 1);
                Assert.Equal(scenario.HeroId, (long)login["desc"]!["heroList"]![0]!["id"]!);
                Assert.Empty(login["desc"]!["costumeInfo"]!.AsArray());
                Assert.Equal(5, login["desc"]!["stagePlayInfo"]!["stageClearInfo"]!.AsArray().Count);
                if (scenario.Name == "first-potential")
                {
                    var stones = state.Items.Where(x => x.ItemId == 20005001).ToArray();
                    Assert.Equal(2, stones.Length);
                    Assert.Equal(new[] { 0, 5 }, stones.Select(x => (int)JsonNode.Parse(x.DetailsJson)!["enLv"]!).Order());
                    Assert.All(stones, x => Assert.Equal("101510100-21-108", (string?)JsonNode.Parse(x.DetailsJson)!["opt"]));
                    Assert.Equal(80, state.Items.Single(x => x.ItemId == 7106).Quantity);
                    var target = state.Items.Single(x => x.ItemId == 20010001);
                    Assert.Equal(0, (int)JsonNode.Parse(target.DetailsJson)!["enLv"]!);
                    Assert.Equal(0, (int)JsonNode.Parse(target.DetailsJson)!["wear"]!);
                    var material = state.Items.Single(x => x.ItemId == 20706001);
                    Assert.Equal(5, (int)JsonNode.Parse(material.DetailsJson)!["enLv"]!);
                }
                else Assert.DoesNotContain(state.Items, x => Iso8Service.IsIso8(x.ItemType));
                Assert.NotNull(await service.HandleAsync(session, "OpenHeroPotential", new Dictionary<string, string>
                { ["heroGroupID"] = "2", ["cKey"] = scenario.Name }));
            }
            await DevelopmentScenarios.RestoreAsync(root);
            foreach (var session in sessions) Assert.Null(await accounts.LoadGameAccountAsync(session));
            await using var db = factory.CreateDbContext();
            Assert.Empty(await db.HeroGrowthReceipts.ToListAsync());
            Assert.Empty(await db.Sessions.ToListAsync());
            var heroes = await db.Characters.OrderBy(x => x.AccountId).ToListAsync();
            Assert.Equal(new[] { 0, 6, 12 }, heroes.Select(x => (int)JsonNode.Parse(x.DetailsJson)!["pg"]!));
            Assert.Single(Directory.GetFiles(root, "before-restore-*.db"));
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ExistingDirectoryAndForeignMarkerAreNeverOverwritten()
    {
        var root = Path.Combine(Path.GetTempPath(), "mff-development", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var sentinel = Path.Combine(root, "mff.db"); await File.WriteAllTextAsync(sentinel, "not-a-test-save");
            await Assert.ThrowsAsync<InvalidOperationException>(() => DevelopmentScenarios.CreateAsync(root, Content));
            await Assert.ThrowsAnyAsync<IOException>(() => DevelopmentScenarios.RestoreAsync(root));
            Assert.Equal("not-a-test-save", await File.ReadAllTextAsync(sentinel));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RunningTestServerPreventsRestoreAndTamperedSnapshotIsRejected()
    {
        var root = Path.Combine(Path.GetTempPath(), "mff-development", Guid.NewGuid().ToString("N"));
        try
        {
            await DevelopmentScenarios.CreateAsync(root, Content);
            await using (var server = new Server(root))
            {
                using var client = server.CreateClient();
                await Assert.ThrowsAnyAsync<IOException>(() => DevelopmentScenarios.RestoreAsync(root));
                Assert.Empty(Directory.GetFiles(root, "before-restore-*.db"));
            }
            await using (var stream = File.OpenWrite(Path.Combine(root, "initial-snapshot.db"))) stream.WriteByte(0);
            await Assert.ThrowsAsync<InvalidDataException>(() => DevelopmentScenarios.RestoreAsync(root));
            Assert.Empty(Directory.GetFiles(root, "before-restore-*.db"));
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class Factory(string root) : IDbContextFactory<GameDbContext>
    { public GameDbContext CreateDbContext() => new(new DbContextOptionsBuilder<GameDbContext>()
        .UseSqlite($"Data Source={Path.Combine(root, "mff.db")};Pooling=False").Options); }
    private sealed class Server(string path) : WebApplicationFactory<Program>
    { protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", path); }
}
