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
    [InlineData("EnchantEquipment", 5)]
    [InlineData("EnchantEquipment", 15)]
    [InlineData("AutoEnchantEquipment", 5)]
    public async Task CrystalAttemptSpendsFreeThenPaidAndPreservesMaterials(string operation, int rank)
    {
        await Seed(rank);
        var before = (await Stored())!;
        var id = (int)JsonNode.Parse(Hero(before).DetailsJson)!["equipments"]![0]!["id"]!;
        var edge = content.Transitions[id];
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = edge.Cash - 1;
            account.Balances.Single(x => x.Resource == "gcashPay").Amount = 5;
            return new JsonObject();
        });
        var p = Request("cash"); p["useCash"] = "1";
        if (operation == "EnchantEquipment") p["isn"] = "";
        var result = Assert.IsType<EquipmentResult>(await service.HandleAsync(session, operation, p));
        Assert.Equal(0, (long)result.Ugi["gcashFree"]!);
        Assert.Equal(4, (long)result.Ugi["gcashPay"]!);
        Assert.Equal(100_000_000, (long)result.Ugi["gcoin"]!);
        Assert.Equal(rank == 5 ? rank + 1 : rank, content.Equipment[(int)result.Equipment["id"]!].Rank);
        if (rank == 15) Assert.True((int)result.Equipment["ep"]! > 0);
        Assert.Empty(result.Items);
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, operation, p)));
        Assert.Equal(4, (await Stored())!.Balances.Single(x => x.Resource == "gcashPay").Amount);
    }

    [Fact]
    public async Task CrystalAutoCompletesEachRandomRankThenCanContinueAndReplayWithoutPayingAgain()
    {
        await Seed(17);
        var source = content.Equipment.Values.Single(x => x.Group == 1 && x.Slot == 1 && x.Rank == 17);
        var firstEdge = content.Transitions[source.Id];
        var firstPoints = content.Points[firstEdge.PointKey!];
        var normal = firstPoints.Outcomes[0].Points;
        var ep = 92592; // Same kind of partially advanced +17 state as the live report.
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            var hero = Hero(account);
            var details = JsonNode.Parse(hero.DetailsJson)!;
            details["equipments"]![0]!["ep"] = ep;
            hero.DetailsJson = details.ToJsonString();
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = 10000;
            account.Balances.Single(x => x.Resource == "gcashPay").Amount = 500;
            return new JsonObject();
        });
        var expectedAttempts = (firstPoints.Maximum - ep + normal - 1) / normal;
        var first = Request("cash-17"); first["useCash"] = "1";
        var upgraded = Assert.IsType<EquipmentResult>(await service.HandleAsync(session, "AutoEnchantEquipment", first));
        Assert.Equal(18, content.Equipment[(int)upgraded.Equipment["id"]!].Rank);
        Assert.Equal(0, (int)upgraded.Equipment["ep"]!);
        Assert.Equal(expectedAttempts, upgraded.TryCount);
        Assert.Equal(10000 - firstEdge.Cash * expectedAttempts, (long)upgraded.Ugi["gcashFree"]!);
        Assert.Null(upgraded.AddEp);
        Assert.Empty(upgraded.Items);
        Assert.Equal(100_000_000, (long)upgraded.Ugi["gcoin"]!);
        var next = Request("cash-18"); next["useCash"] = "1";
        var second = Assert.IsType<EquipmentResult>(await service.HandleAsync(session, "AutoEnchantEquipment", next));
        Assert.Equal(19, content.Equipment[(int)second.Equipment["id"]!].Rank);
        Assert.True(second.TryCount > 1);
        using var reopened = Administration();
        var replay = new EquipmentService(reopened, content, (_, _) => throw new InvalidOperationException("Retry rerolled"));
        Assert.Equal(Json(upgraded), Json(await replay.HandleAsync(session, "AutoEnchantEquipment", first)));
        var after = (await reopened.LoadGameAccountAsync(session))!;
        Assert.Equal(19, content.Equipment[(int)JsonNode.Parse(Hero(after).DetailsJson)!["equipments"]![0]!["id"]!].Rank);
        Assert.Equal((long)second.Ugi["gcashFree"]!, after.Balances.Single(x => x.Resource == "gcashFree").Amount);
    }

    [Fact]
    public async Task CrystalAutoKeepsOnlyAffordableAttemptsAndRollsBackIfReceiptWriteFails()
    {
        await Seed(17);
        var source = content.Equipment.Values.Single(x => x.Group == 1 && x.Slot == 1 && x.Rank == 17);
        var edge = content.Transitions[source.Id];
        var ep = content.Points[edge.PointKey!].Outcomes[0].Points;
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = edge.Cash * 2 + 1;
            account.Balances.Single(x => x.Resource == "gcashPay").Amount = 0;
            return new JsonObject();
        });
        var p = Request("cash-budget"); p["useCash"] = "1";
        await using var db = factory.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailCashAuto BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'cash auto receipt fault'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.HandleAsync(session, "AutoEnchantEquipment", p));
        var intact = (await Stored())!;
        Assert.Equal(edge.Cash * 2 + 1, intact.Balances.Single(x => x.Resource == "gcashFree").Amount);
        Assert.Equal(0, (int)JsonNode.Parse(Hero(intact).DetailsJson)!["equipments"]![0]!["ep"]!);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailCashAuto;");
        var partial = Assert.IsType<EquipmentResult>(await service.HandleAsync(session, "AutoEnchantEquipment", p));
        Assert.Equal(2, partial.TryCount);
        Assert.Equal(source.Id, (int)partial.Equipment["id"]!);
        Assert.Equal(ep * 2, (int)partial.Equipment["ep"]!);
        Assert.Equal(1, (long)partial.Ugi["gcashFree"]!);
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
