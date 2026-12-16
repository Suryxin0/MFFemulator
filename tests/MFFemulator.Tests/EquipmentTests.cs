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

public sealed class EquipmentTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "mff-equipment", Guid.NewGuid().ToString("N"));
    private Factory factory = null!;
    private AccountAdministration accounts = null!;
    private AccountSession session = null!;
    private EquipmentContent content = null!;
    private EquipmentService service = null!;
    private static string FilePath(string name) => Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", name);
    private AccountAdministration Administration() => new(factory, StarterTemplateLoader.Load(FilePath("starter-template.json")),
        new FixedTime(), Path.Combine(directory, "backups"));
    private static string Json(object? value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        factory = new Factory(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={Path.Combine(directory, "mff.db")};Pooling=False;Foreign Keys=True").Options);
        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        db.ServerStates.Add(new ServerState());
        await db.SaveChangesAsync();
        accounts = Administration();
        await accounts.CreateAsync("Equipment A");
        session = await accounts.OpenSelectedSessionAsync();
        content = EquipmentContent.Load(FilePath("equipment-content.json"));
        service = new EquipmentService(accounts, content, (min, _) => min);
    }

    private AccountCharacter Hero(Account account) => account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1);
    private Task<Account?> Stored() => accounts.LoadGameAccountAsync(session);
    private async Task Seed(int rank, long gold = 100000000, int slot = 1)
    {
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            var hero = Hero(account); hero.Level = 80;
            var value = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            var eq = value["equipments"]!.AsArray().Select(x => x!.AsObject()).Single(x => (int)x["type"]! == slot);
            eq["id"] = content.Equipment.Values.Single(x => x.Group == 1 && x.Slot == slot && x.Rank == rank).Id;
            eq["ep"] = 0;
            eq["opt"] = "1010100-1-13";
            eq["extra"] = new JsonObject { ["kept"] = null };
            hero.DetailsJson = value.ToJsonString();
            account.Balances.Single(x => x.Resource == "gcoin").Amount = gold;
            account.Items.Clear();
            foreach (var (id, index) in content.Transitions.Values.SelectMany(x => x.Materials).GroupBy(x => x.Id)
                .Select(x => x.First()).Select((x, index) => (x, index)))
                account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 1000 + index,
                    ItemId = id.Id, ItemType = id.Type, Quantity = 1000000,
                    DetailsJson = "{\"lockYN\":1,\"extra\":null}" });
            return new JsonObject();
        });
    }

    private Dictionary<string, string> Request(string key = "test", int slot = 1) => new()
    { ["heroGroupID"] = "1", ["equipType"] = slot.ToString(), ["useCash"] = "0", ["cKey"] = key, ["uID"] = "ignored" };

    private async Task<Dictionary<string, string>> Manual(string key = "test", int slot = 1)
    {
        var account = (await Stored())!;
        var eq = JsonNode.Parse(Hero(account).DetailsJson)!["equipments"]!.AsArray()
            .Single(x => (int)x!["type"]! == slot)!;
        var edge = content.Transitions[(int)eq["id"]!];
        var p = Request(key, slot);
        p["isn"] = Convert.ToBase64String(Encoding.ASCII.GetBytes(string.Join(',', edge.Materials
            .Select(x => account.Items.First(i => i.ItemId == x.Id).InstanceId))));
        return p;
    }

    [Fact]
    public void TargetContentHasNewGroupsAndEveryEdgeHasACompleteCurrentDependency()
    {
        Assert.Equal("12.4.1", content.SourceVersion);
        Assert.Equal("623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7", content.BundleSha256);
        Assert.Contains(content.Equipment.Values, x => x.Group == 297);
        Assert.All(content.Transitions, pair =>
        {
            var before = content.Equipment[pair.Key]; var after = content.Equipment[pair.Value.Target];
            Assert.Equal(before.Group, after.Group); Assert.Equal(before.Slot, after.Slot);
            Assert.Equal(before.Rank + 1, after.Rank);
            if (pair.Value.Mode == "random") Assert.True(content.Points.ContainsKey(pair.Value.PointKey!));
        });
    }

    [Theory]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(24)]
    [InlineData(29)]
    public async Task SingleAttemptPreservesFieldsConsumesMaterialsAndReplaysExactly(int rank)
    {
        await Seed(rank);
        var p = await Manual();
        var before = (await Stored())!;
        var result = Assert.IsType<EquipmentResult>(await service.HandleAsync(session, "EnchantEquipment", p));
        var target = content.Equipment[content.Transitions[(int)JsonNode.Parse(Hero(before).DetailsJson)!["equipments"]![0]!["id"]!].Target];
        var random = rank >= 15;
        Assert.Equal(random ? rank : rank + 1, content.Equipment[(int)result.Equipment["id"]!].Rank);
        Assert.Equal(random, result.AddEp is not null);
        if (random) Assert.Equal(result.AddEp, (int)result.Equipment["ep"]!);
        Assert.NotNull(result.Equipment["extra"]);
        var after = Json(await Stored());
        p["uID"] = "different ignored account";
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "EnchantEquipment", p)));
        Assert.Equal(after, Json(await Stored()));
        Assert.Equal(target.Slot, (int)result.Equipment["type"]!);
    }

    [Theory]
    [InlineData(5, 15)]
    [InlineData(15, 16)]
    [InlineData(24, 25)]
    [InlineData(29, 30)]
    public async Task AutomaticUpgradeUsesTheCorrectBatchBoundaryAndPersists(int start, int finish)
    {
        await Seed(start);
        var result = Assert.IsType<EquipmentResult>(await service.HandleAsync(session, "AutoEnchantEquipment", Request()));
        Assert.Equal(finish, content.Equipment[(int)result.Equipment["id"]!].Rank);
        Assert.Equal(0, (int)result.Equipment["ep"]!);
        Assert.True(result.TryCount > 0);
        Assert.Null(result.AddEp);
        using var reopened = Administration();
        var account = (await reopened.LoadGameAccountAsync(session))!;
        Assert.Equal((int)result.Equipment["id"]!, (int)JsonNode.Parse(Hero(account).DetailsJson)!["equipments"]![0]!["id"]!);
    }

    [Fact]
    public async Task EquipmentChangesAreIsolatedAndReceiptFailureRollsBackInventoryAndRandomProgress()
    {
        await Seed(15);
        var id = await accounts.CreateAsync("Untouched B"); await accounts.SelectAsync(id);
        var b = await accounts.OpenSelectedSessionAsync(); var beforeB = Json(await accounts.LoadGameAccountAsync(b));
        var before = Json(await Stored());
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailEquip BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'equipment receipt fault'); END;");
            await Assert.ThrowsAsync<DbUpdateException>(() => service.HandleAsync(session, "AutoEnchantEquipment", Request()));
            Assert.Equal(before, Json(await Stored()));
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailEquip;");
        }
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => service.HandleAsync(session, "AutoEnchantEquipment", Request())));
        await using var check = factory.CreateDbContext();
        Assert.Single(await check.HeroGrowthReceipts.ToListAsync());
        Assert.Equal(beforeB, Json(await accounts.LoadGameAccountAsync(b)));
    }

    [Fact]
    public async Task OptionChangeRetainsEachOptionValueAndReceiptSurvivesSchemaRoundtrip()
    {
        await Seed(15);
        var p = Request(); p["flag"] = "0"; p["targetOptionType"] = "0";
        var result = Assert.IsType<EquipmentResult>(await service.HandleAsync(session, "ChangeEquipmentOption", p));
        Assert.Single(result.Option!.Attempts);
        Assert.EndsWith("-13", (string)result.Equipment["opt"]!);
        await using (var db = factory.CreateDbContext())
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261216052603_StoryRunReceipts");
            await migrator.MigrateAsync();
        }
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "ChangeEquipmentOption", p)));
        var backup = await accounts.ResetAsync(session.AccountId);
        Assert.Null(await accounts.LoadGameAccountAsync(session));
        Assert.True(File.Exists(backup));
        await using var original = new GameDbContext(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={backup};Mode=ReadOnly;Pooling=False").Options);
        Assert.Single(await original.HeroGrowthReceipts.ToListAsync());
    }

    [Fact]
    public async Task SelectedHistoricalMaterialStacksAreConsumedWithoutTouchingOtherInstances()
    {
        await Seed(5);
        var account = (await Stored())!;
        var eq = JsonNode.Parse(Hero(account).DetailsJson)!["equipments"]![0]!;
        var edge = content.Transitions[(int)eq["id"]!];
        var material = edge.Materials.First();
        var original = account.Items.Single(x => x.ItemId == material.Id);
        await accounts.ExecuteAsync<JsonObject>(session, (saved, _) =>
        {
            saved.Items.Single(x => x.InstanceId == original.InstanceId).Quantity = 1;
            saved.Items.Add(new AccountItem { AccountId = saved.Id, InstanceId = 90000,
                ItemId = material.Id, ItemType = material.Type, Quantity = material.Quantity,
                DetailsJson = "{\"lockYN\":1,\"retained\":null}" });
            return new JsonObject();
        });
        var p = await Manual();
        var serials = Encoding.ASCII.GetString(Convert.FromBase64String(p["isn"]));
        p["isn"] = Convert.ToBase64String(Encoding.ASCII.GetBytes(serials + ",90000"));
        var result = Assert.IsType<EquipmentResult>(await service.HandleAsync(session, "EnchantEquipment", p));
        Assert.Contains(result.Items, x => x.InstanceId == original.InstanceId && x.Quantity == 0);
        Assert.Contains(result.Items, x => x.InstanceId == 90000 && x.Quantity == 1 && x.LockYN == 1);
        Assert.Equal("{\"lockYN\":1,\"retained\":null}", (await Stored())!.Items.Single(x => x.InstanceId == 90000).DetailsJson);
    }

    [Fact]
    public async Task RandomAutoThatCannotFinishDoesNotCommitPartialCostsOrProgress()
    {
        var source = content.Equipment.Values.Single(x => x.Group == 1 && x.Slot == 1 && x.Rank == 15);
        var edge = content.Transitions[source.Id];
        await Seed(15, edge.Coin);
        var before = Json(await Stored());
        Assert.Null(await service.HandleAsync(session, "AutoEnchantEquipment", Request()));
        Assert.Equal(before, Json(await Stored()));
        await using var db = factory.CreateDbContext();
        Assert.Empty(await db.HeroGrowthReceipts.ToListAsync());
    }

    [Fact]
    public async Task OptionBatchStopsAtItsTargetAndDoesNotRedrawOnReplay()
    {
        await Seed(15);
        var draws = 0;
        var predictable = new EquipmentService(accounts, content, (min, _) => { draws++; return min; });
        var p = Request(); p["flag"] = "1";
        var definition = content.Equipment.Values.Single(x => x.Group == 1 && x.Slot == 1 && x.Rank == 15);
        p["targetOptionType"] = content.Options[definition.OptionGroup][0].Type.ToString();
        var result = Assert.IsType<EquipmentResult>(await predictable.HandleAsync(session, "ChangeEquipmentOption", p));
        Assert.Equal(1, result.TryCount);
        var count = draws;
        Assert.Equal(Json(result), Json(await predictable.HandleAsync(session, "ChangeEquipmentOption", p)));
        Assert.Equal(count, draws);
    }

    public Task DisposeAsync()
    {
        accounts.Dispose(); SqliteConnection.ClearAllPools(); Directory.Delete(directory, true);
        return Task.CompletedTask;
    }
    private sealed class Factory(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
    { public GameDbContext CreateDbContext() => new(options); }
    private sealed class FixedTime : TimeProvider
    { public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(1797426000); }
}
