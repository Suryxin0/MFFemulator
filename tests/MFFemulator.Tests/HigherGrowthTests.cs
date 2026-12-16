using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MFFemulator.Tests;

public sealed class HigherGrowthTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "mff-higher-growth", Guid.NewGuid().ToString("N"));
    private Factory factory = null!;
    private AccountAdministration accounts = null!;
    private AccountSession session = null!;
    private HigherGrowthContent content = null!;
    private EquipmentContent equipment = null!;
    private HeroGrowthContent basic = null!;
    private HigherGrowthService service = null!;
    private static string PathFor(string name) => Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", name);
    private static string Json(object? value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
    private static string B64(string text) => Convert.ToBase64String(Encoding.ASCII.GetBytes(text));
    private static AccountCharacter Hero(Account a) => a.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 2);
    private Task<Account?> Stored() => accounts.LoadGameAccountAsync(session);
    private AccountAdministration Administration() => new(factory, StarterTemplateLoader.Load(PathFor("starter-template.json")),
        new FixedTime(), Path.Combine(directory, "backups"));
    private static Dictionary<string, string> P(string key) => new() { ["heroGroupID"] = "2", ["cKey"] = key };

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        factory = new Factory(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={Path.Combine(directory, "mff.db")};Pooling=False;Foreign Keys=True").Options);
        await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        db.ServerStates.Add(new ServerState()); await db.SaveChangesAsync();
        accounts = Administration(); await accounts.CreateAsync("Higher A"); session = await accounts.OpenSelectedSessionAsync();
        content = HigherGrowthContent.Load(PathFor("higher-growth-content.json"));
        equipment = EquipmentContent.Load(PathFor("equipment-content.json"));
        basic = HeroGrowthContent.Load(PathFor("hero-growth-content.json"));
        service = new HigherGrowthService(accounts, content, equipment, basic, (min, _) => min);
        await Seed();
    }

    private Task<JsonObject?> Seed(int tier = 2, int pg = 0, int level = 60, int rank = 20, int search = 100000) =>
        accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            var form = content.Heroes.Values.Single(x => x.Group == 2 && x.Tier == tier && x.Grade == 6 && x.Uniform == 0);
            account.Characters.RemoveAll(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 2);
            var details = basic.Summons[2].Hero.DeepClone().AsObject();
            foreach (var name in new[] { "id", "lv", "exp" }) details.Remove(name);
            details["grade"] = 6; details["aLv"] = 6; details["pg"] = pg; details["mLv"] = level;
            details["psp"] = search; details["rpup"] = 0;
            details["preserved"] = new JsonObject { ["nested"] = null };
            details["cosID"] = 987654; // Preserve serialized costume identity, do not replace with uniform group.
            details["skill"] = new JsonArray(form.Skills.Take(6).Select((x, i) => (JsonNode)JsonValue.Create(x + (i == 3 ? 0 : 3))!).ToArray());
            foreach (var entry in details["equipments"]!.AsArray())
            {
                var gear = equipment.Equipment.Values.Single(x => x.Group == 2 && x.Slot == (int)entry!["type"]! && x.Rank == rank);
                entry!["id"] = gear.Id; entry["opt"] = "source-options";
            }
            account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id,
                Level = level, Experience = 0, DetailsJson = details.ToJsonString() });
            var profile = account.Progress.Single(x => x.Name == "accountInfo");
            var value = JsonNode.Parse(profile.ValueJson)!.AsObject();
            value["heroID"] = new JsonArray(form.Id, 0, 0); value["repHeroId"] = form.Id;
            profile.ValueJson = value.ToJsonString();
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 100000000;
            account.Items.Clear();
            var materials = content.Potentials.Values.SelectMany(x => x.Materials.Select(m => (m.Id, m.Type)))
                .Concat(content.Tiers.Values.SelectMany(x => x.Materials.Select(m => (m.Id, m.Type))))
                .Concat(new[] { (9982, 0), (1000002, 100), (1000001, 100) }).DistinctBy(x => x.Item1);
            foreach (var (id, type) in materials)
                account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = id, ItemId = id,
                    ItemType = type, Quantity = 100000, DetailsJson = "{\"lockYN\":1,\"unknown\":null}" });
            return new JsonObject();
        });

    private static Dictionary<string, string> MaterialRequest(string key, params (long Isn, long Quantity)[] selected)
    {
        var p = P(key); p["cnt"] = selected.Sum(x => x.Quantity).ToString();
        p["data"] = B64(string.Join(',', selected.Select(x => $"{x.Isn}-{x.Quantity}"))); return p;
    }

    private async Task<HigherGrowthResult> Enhance(string key)
    {
        var value = JsonNode.Parse(Hero((await Stored())!).DetailsJson)!;
        var row = content.Potentials[$"2:{(int)value["pg"]!}"];
        var material = row.Materials[0];
        var count = (row.SuccessPoints + material.Points - 1) / material.Points;
        return Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "UpgradeHeroPotential",
            MaterialRequest(key, (material.Id, count))));
    }

    [Theory]
    [InlineData(2, 0, 60, 20, 1)]
    [InlineData(3, 6, 70, 25, 7)]
    [InlineData(4, 12, 80, 30, 13)]
    public async Task AllThreePotentialOpeningsUseExistingSearchAndKeepOtherProgress(int tier, int pg, int level, int rank, int expected)
    {
        await Seed(tier, pg, level, rank);
        var before = (await Stored())!; var request = P("open");
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "OpenHeroPotential", request));
        Assert.Equal(expected, (int)result.Hero["pg"]!); Assert.Equal(0, (int)result.Hero["psp"]!);
        Assert.Equal(before.Items.Select(x => x.Quantity), (await Stored())!.Items.Select(x => x.Quantity));
        Assert.Equal(before.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson,
            (await Stored())!.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson);
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "OpenHeroPotential", request)));
        Assert.Equal(987654, (int)result.Hero["cosID"]!); Assert.NotNull(result.Hero["preserved"]);
    }

    [Fact]
    public async Task IncompleteSearchIsNeverInventedByOpening()
    {
        await Seed(search: 99999); var before = Json(await Stored());
        Assert.Null(await service.HandleAsync(session, "OpenHeroPotential", P("search")));
        Assert.Equal(before, Json(await Stored()));
    }

    [Theory]
    [InlineData(2, 1, 60, 20, 2, 62)]
    [InlineData(3, 7, 70, 25, 8, 72)]
    [InlineData(4, 13, 80, 30, 14, 82)]
    public async Task PotentialEnhancementUsesEachCurrentBandAndPersistsCap(int tier, int pg, int level, int rank, int target, int cap)
    {
        await Seed(tier, pg, level, rank);
        var before = (await Stored())!;
        var result = await Enhance("enhance");
        Assert.True(result.Success); Assert.Equal(target, (int)result.Hero["pg"]!); Assert.Equal(cap, (int)result.Hero["mLv"]!);
        Assert.Equal(level, (int)result.Hero["lv"]!); Assert.Equal(0, (int)result.Hero["rpup"]!);
        Assert.Equal(before.Balances.Single(x => x.Resource == "gcoin").Amount
            - content.Potentials[$"2:{pg}"].CoinPerPercent * 100, (long)result.Ugi["gcoin"]!);
        using var reopened = Administration();
        Assert.Equal(cap, (int)JsonNode.Parse(Hero((await reopened.LoadGameAccountAsync(session))!).DetailsJson)!["mLv"]!);
    }

    [Fact]
    public async Task FailureRetainsHalfPointsAndRetryDoesNotRedrawOrSpend()
    {
        await Seed(pg: 1);
        var failing = new HigherGrowthService(accounts, content, equipment, basic, (_, max) => max - 1);
        var request = MaterialRequest("failure", (1140001, 1));
        var result = Assert.IsType<HigherGrowthResult>(await failing.HandleAsync(session, "UpgradeHeroPotential", request));
        Assert.False(result.Success); Assert.Equal(1, (int)result.Hero["pg"]!);
        Assert.Equal(content.Potentials["2:1"].Materials[0].Points / 2, (int)result.Hero["rpup"]!);
        var snapshot = Json(await Stored());
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "UpgradeHeroPotential", request)));
        Assert.Equal(snapshot, Json(await Stored()));
    }

    [Fact]
    public async Task SameMaterialAcrossHistoricalStacksIsConsumedByExactSerial()
    {
        await Seed(pg: 1);
        await accounts.ExecuteAsync<JsonObject>(session, (a, _) =>
        {
            a.Items.Add(new AccountItem { AccountId = a.Id, InstanceId = 9000001, ItemId = 1140001,
                ItemType = 114, Quantity = 5, DetailsJson = "{}" }); return new JsonObject();
        });
        var before = (await Stored())!;
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "UpgradeHeroPotential",
            MaterialRequest("stacks", (9000001, 5), (1140001, 40))));
        Assert.True(result.Success); Assert.Equal(0, result.Items.Single(x => x.InstanceId == 9000001).Quantity);
        Assert.DoesNotContain((await Stored())!.Items, x => x.InstanceId == 9000001);
        Assert.Equal(before.Items.Single(x => x.InstanceId == 1140001).Quantity - 40,
            (await Stored())!.Items.Single(x => x.InstanceId == 1140001).Quantity);
    }

    [Theory]
    [InlineData(2, 2, 60, 20, 62)]
    [InlineData(3, 8, 70, 25, 72)]
    [InlineData(4, 14, 80, 30, 82)]
    public async Task MaterialExperienceReachesCurrentCapWithoutUnlockingNext(int tier, int pg, int level, int rank, int cap)
    {
        await Seed(tier, pg, level, rank);
        await accounts.ExecuteAsync<JsonObject>(session, (a, _) =>
        {
            var h = Hero(a); var v = JsonNode.Parse(h.DetailsJson)!; v["mLv"] = cap; h.DetailsJson = v.ToJsonString();
            return new JsonObject();
        });
        var request = MaterialRequest("level", pg == 14 ? (9982, 100000) : (1000002, 100000));
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "PHUseHeroMap", request));
        Assert.Equal(cap, (int)result.Hero["lv"]!); Assert.Equal(0, (long)result.Hero["exp"]!);
        Assert.Equal(pg, (int)result.Hero["pg"]!); Assert.Equal(100000000, (long)result.Ugi["gcoin"]!);
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "PHUseHeroMap", request)));
    }

    [Fact]
    public async Task OwnAndOtherFragmentsUseDifferentSecondPotentialExperience()
    {
        await Seed(tier: 3, pg: 8, level: 70, rank: 25);
        await accounts.ExecuteAsync<JsonObject>(session, (a, _) =>
        { var h = Hero(a); var v = JsonNode.Parse(h.DetailsJson)!; v["mLv"] = 72; h.DetailsJson = v.ToJsonString(); return new JsonObject(); });
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "PHUseHeroMap",
            MaterialRequest("mixed", (1000002, 1), (1000001, 1))));
        Assert.Equal(123200 + 98560, (long)result.Hero["exp"]!);
    }

    [Theory]
    [InlineData(1, 0, 60, 20, 2)]
    [InlineData(2, 6, 70, 25, 3)]
    public async Task TierUpgradePreservesSkillsCostumeDeckAndOtherFields(int tier, int pg, int level, int rank, int target)
    {
        await Seed(tier, pg, level, rank);
        var before = (await Stored())!;
        var request = P("tier");
        var rule = content.Tiers[$"2:{tier}"];
        request["isn"] = B64(string.Join(',', rule.Materials.Select(x => x.Id)));
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "UpgradeHeroTier", request));
        Assert.Equal(target, content.Heroes[(long)result.Hero["id"]!].Tier);
        Assert.Equal(JsonNode.Parse(Hero(before).DetailsJson)!["skill"]!.AsArray().Select(x => (int)x! % 100),
            result.Hero["skill"]!.AsArray().Select(x => (int)x! % 100));
        Assert.Equal(987654, (int)result.Hero["cosID"]!); Assert.NotNull(result.Hero["preserved"]);
        var profile = JsonNode.Parse((await Stored())!.Progress.Single(x => x.Name == "accountInfo").ValueJson)!;
        Assert.Equal((long)result.Hero["id"]!, (long)profile["heroID"]![0]!);
        Assert.Equal((long)result.Hero["id"]!, (long)profile["repHeroId"]!);
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "UpgradeHeroTier", request)));
        Assert.Equal(100000000 - rule.Coin, (long)result.Ugi["gcoin"]!);
        using var reopened = Administration();
        Assert.Equal((long)result.Hero["id"]!, Hero((await reopened.LoadGameAccountAsync(session))!).CharacterId);
    }

    [Fact]
    public async Task ReceiptFailureRollsBackAndAccountsStayIsolated()
    {
        await Seed(pg: 1);
        var otherId = await accounts.CreateAsync("Other"); await accounts.SelectAsync(otherId);
        var other = await accounts.OpenSelectedSessionAsync(); var untouched = Json(await accounts.LoadGameAccountAsync(other));
        var before = Json(await Stored());
        await using var db = factory.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailHigher BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'higher fault'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => Enhance("failure"));
        Assert.Equal(before, Json(await Stored()));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailHigher;");
        await Enhance("failure"); Assert.Equal(untouched, Json(await accounts.LoadGameAccountAsync(other)));
    }

    [Fact]
    public async Task TierReplacementAndAgentProgressRollBackOnReceiptWriteFailure()
    {
        await Seed(tier: 1);
        var request = P("tier-fault"); request["isn"] = B64(string.Join(',', content.Tiers["2:1"].Materials.Select(x => x.Id)));
        var before = Json(await Stored());
        await using var db = factory.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailTier BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'tier fault'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.HandleAsync(session, "UpgradeHeroTier", request));
        Assert.Equal(before, Json(await Stored()));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailTier;");
        Assert.NotNull(await service.HandleAsync(session, "UpgradeHeroTier", request));
    }

    [Fact]
    public async Task ConcurrentSameRequestHasOneChargeAndResetKeepsRecoverableBackup()
    {
        await Seed(pg: 1);
        var row = content.Potentials["2:1"]; var material = row.Materials[0];
        var request = MaterialRequest("concurrent", (material.Id, (row.SuccessPoints + material.Points - 1) / material.Points));
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => service.HandleAsync(session, "UpgradeHeroPotential", request)));
        Assert.All(results, x => Assert.Equal(Json(results[0]), Json(x)));
        Assert.Equal(100000000 - row.CoinPerPercent * 100, (long)results[0]!.Ugi["gcoin"]!);
        var backup = await accounts.ResetAsync(session.AccountId);
        await using var restored = new GameDbContext(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={backup};Pooling=False").Options);
        Assert.Single(await restored.HeroGrowthReceipts.ToListAsync());
        Assert.Null(await service.HandleAsync(session, "UpgradeHeroPotential", request));
    }

    [Fact]
    public async Task AllNewReceiptKindsSurviveDownUpMigration()
    {
        await service.HandleAsync(session, "OpenHeroPotential", P("open")); await Enhance("enhance");
        await service.HandleAsync(session, "PHUseHeroMap", MaterialRequest("level", (1000002, 1)));
        await Seed(tier: 1);
        var request = P("tier"); request["isn"] = B64(string.Join(',', content.Tiers["2:1"].Materials.Select(x => x.Id)));
        await service.HandleAsync(session, "UpgradeHeroTier", request);
        await using var db = factory.CreateDbContext();
        var before = await db.HeroGrowthReceipts.OrderBy(x => x.RequestKey).Select(x => x.ValueJson).ToListAsync();
        Assert.Equal(4, before.Count);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261216052603_StoryRunReceipts");
        await migrator.MigrateAsync();
        Assert.Equal(before, await db.HeroGrowthReceipts.OrderBy(x => x.RequestKey).Select(x => x.ValueJson).ToListAsync());
    }

    public Task DisposeAsync() { accounts.Dispose(); SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); return Task.CompletedTask; }
    private sealed class Factory(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
    { public GameDbContext CreateDbContext() => new(options); }
    private sealed class FixedTime : TimeProvider
    { public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(1797426000); }
}
