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

public sealed class HeroTypeTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "mff-hero-type", Guid.NewGuid().ToString("N"));
    private Factory factory = null!;
    private AccountAdministration accounts = null!;
    private AccountSession session = null!;
    private HeroTypeContent content = null!;
    private HeroTypeService service = null!;
    private static string PathFor(string name) => Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", name);
    private AccountAdministration Administration() => new(factory, StarterTemplateLoader.Load(PathFor("starter-template.json")),
        new FixedTime(), Path.Combine(directory, "backups"));
    private static string Json(object? value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
    private static string B64(string text) => Convert.ToBase64String(Encoding.ASCII.GetBytes(text));
    private static AccountCharacter Hero(Account account) => account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1);
    private Task<Account?> Stored() => accounts.LoadGameAccountAsync(session);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        factory = new Factory(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={Path.Combine(directory, "mff.db")};Pooling=False;Foreign Keys=True").Options);
        await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        db.ServerStates.Add(new ServerState()); await db.SaveChangesAsync();
        accounts = Administration(); await accounts.CreateAsync("Type A"); session = await accounts.OpenSelectedSessionAsync();
        content = HeroTypeContent.Load(PathFor("hero-type-content.json"));
        service = new HeroTypeService(accounts, content, (min, _) => min);
        await Seed();
    }

    private Task<JsonObject?> Seed(int level = 60, int pg = 1, int attr = 0) => accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
    {
        var hero = Hero(account); hero.Level = level;
        var value = JsonNode.Parse(hero.DetailsJson)!.AsObject(); value["pg"] = pg; value["attrLv"] = attr;
        value["typeTestUnknown"] = new JsonObject { ["kept"] = null }; hero.DetailsJson = value.ToJsonString();
        account.Balances.Single(x => x.Resource == "gcoin").Amount = 100000000;
        account.Items.Clear();
        foreach (var m in content.Rules.Values.DistinctBy(x => x.MaterialId))
            account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = m.MaterialId,
                ItemId = m.MaterialId, ItemType = m.MaterialType, Quantity = 100000,
                DetailsJson = "{\"lockYN\":1,\"extra\":null}" });
        foreach (var ticket in content.Tickets)
            account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = ticket.Key,
                ItemId = ticket.Key, ItemType = 321, Quantity = 2, DetailsJson = "{}" });
        return new JsonObject();
    });

    private async Task<Dictionary<string, string>> Request(string key)
    {
        var hero = Hero((await Stored())!); var value = JsonNode.Parse(hero.DetailsJson)!;
        var rule = content.Rules[$"{content.Heroes[hero.CharacterId]}:{(int)value["attrLv"]! + 1}"];
        return new() { ["heroGroupID"] = "1", ["isn"] = B64(rule.MaterialId.ToString()), ["cKey"] = key };
    }

    [Fact]
    public async Task AllSixRanksConsumeCurrentMaterialsAndPersistWithoutChangingPrerequisiteClears()
    {
        var start = (await Stored())!;
        var clears = start.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson;
        for (var rank = 1; rank <= 6; rank++)
        {
            var p = await Request(rank.ToString());
            var before = (await Stored())!;
            var result = Assert.IsType<HeroTypeResult>(await service.HandleAsync(session, "EnchantHeroAttribute", p));
            Assert.True(result.Success); Assert.Equal(rank, result.Level);
            var rule = content.Rules[$"{content.Heroes[Hero(before).CharacterId]}:{rank}"];
            Assert.Equal(before.Balances.Single(x => x.Resource == "gcoin").Amount - rule.Coin, (long)result.Ugi["gcoin"]!);
            Assert.Equal(before.Items.Single(x => x.InstanceId == result.Item.InstanceId).Quantity - rule.Quantity, result.Item.Quantity);
            Assert.Equal(Json(result), Json(await service.HandleAsync(session, "EnchantHeroAttribute", p)));
        }
        using var reopened = Administration(); var saved = (await reopened.LoadGameAccountAsync(session))!;
        Assert.Equal(6, (int)JsonNode.Parse(Hero(saved).DetailsJson)!["attrLv"]!);
        Assert.NotNull(JsonNode.Parse(Hero(saved).DetailsJson)!["typeTestUnknown"]);
        Assert.Equal(clears, saved.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson);
    }

    [Fact]
    public async Task RandomFailureStillCostsMaterialsButRetryNeverRollsAgain()
    {
        await Seed(attr: 1); var p = await Request("failure"); var before = (await Stored())!;
        var failing = new HeroTypeService(accounts, content, (_, max) => max - 1);
        var result = Assert.IsType<HeroTypeResult>(await failing.HandleAsync(session, "EnchantHeroAttribute", p));
        Assert.False(result.Success); Assert.Equal(1, result.Level);
        Assert.True((long)result.Ugi["gcoin"]! < before.Balances.Single(x => x.Resource == "gcoin").Amount);
        var saved = Json(await Stored());
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "EnchantHeroAttribute", p)));
        Assert.Equal(saved, Json(await Stored()));
    }

    [Fact]
    public async Task TicketAndNormalReceiptsRoundTripTogetherAndResetBackupKeepsBoth()
    {
        var normal = Assert.IsType<HeroTypeResult>(await service.HandleAsync(session, "EnchantHeroAttribute", await Request("normal")));
        var ticket = content.Tickets.First(x => x.Value > 1);
        var p = new Dictionary<string, string> { ["heroGroupID"] = "1", ["itemType"] = "321", ["isn"] = ticket.Key.ToString(), ["cKey"] = "ticket" };
        var result = Assert.IsType<HeroTypeResult>(await service.HandleAsync(session, "UseItem", p));
        Assert.Equal(ticket.Value, result.Level); Assert.Equal(1, result.Item.Quantity);
        await using (var db = factory.CreateDbContext())
        { var migrator = db.GetService<IMigrator>(); await migrator.MigrateAsync("20261216052603_StoryRunReceipts"); await migrator.MigrateAsync(); }
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "UseItem", p)));
        var backup = await accounts.ResetAsync(session.AccountId);
        await using var restored = new GameDbContext(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={backup};Mode=ReadOnly;Pooling=False").Options);
        Assert.Equal(2, await restored.HeroGrowthReceipts.CountAsync());
        Assert.Null(await Stored());
    }

    [Theory]
    [InlineData(59, 1)]
    [InlineData(60, 0)]
    public async Task CurrentClientLevelAndPotentialPrerequisitesLeaveStateUnchanged(int level, int pg)
    {
        await Seed(level, pg); var before = Json(await Stored());
        Assert.Null(await service.HandleAsync(session, "EnchantHeroAttribute", await Request("locked")));
        Assert.Equal(before, Json(await Stored()));
    }

    [Fact]
    public async Task ReceiptSaveFailureRollsBackAndOtherAccountIsUntouched()
    {
        var id = await accounts.CreateAsync("Other"); await accounts.SelectAsync(id);
        var other = await accounts.OpenSelectedSessionAsync(); var untouched = Json(await accounts.LoadGameAccountAsync(other));
        var p = await Request("rollback"); var before = Json(await Stored());
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailType BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'type fault'); END;");
            await Assert.ThrowsAsync<DbUpdateException>(() => service.HandleAsync(session, "EnchantHeroAttribute", p));
            Assert.Equal(before, Json(await Stored()));
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailType;");
        }
        Assert.NotNull(await service.HandleAsync(session, "EnchantHeroAttribute", p));
        Assert.Equal(untouched, Json(await accounts.LoadGameAccountAsync(other)));
    }

    public Task DisposeAsync() { accounts.Dispose(); SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); return Task.CompletedTask; }
    private sealed class Factory(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
    { public GameDbContext CreateDbContext() => new(options); }
    private sealed class FixedTime : TimeProvider
    { public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(1797426000); }
}
