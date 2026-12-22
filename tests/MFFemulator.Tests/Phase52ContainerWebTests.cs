using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task SwordSelectorCreatesARealSwordAndKeepsItsReceiptAcrossRestart()
    {
        const int selector = 2423, pick = 406, swordId = 700000006;
        using var fixture = await Fixture.Create();
        string request;
        JsonObject receipt;
        long serial;
        await using (var server = fixture.Start(draw: _ => 0))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var account = await Read(accounts, session);
            var gm = server.Services.GetRequiredService<GameMasterDelivery>();
            Assert.Equal(GrantRoute.Selector, await gm.GrantAsync(account.Id, account.Generation, selector, 2));
            var mails = (await GmInbox(http, session)).Where(row => (int?)row?["aID"] == selector).ToArray();
            Assert.Equal(2, mails.Length);
            Assert.All(mails, mail => Assert.Equal(1, (int)mail!["aQty"]!));
            request = $"AcquireMailItem?mailNo={mails[0]!["no"]}&chosenType=2&pickItemID={pick}&cKey=sword-mail";
            receipt = await Send(http, session, request);
            var sword = Assert.Single(receipt["desc"]!["updateItemList"]!.AsArray())!;
            serial = (long)sword["isn"]!;
            Assert.Equal(swordId, (int)sword["id"]!);
            Assert.Equal(6, (int)sword["enLv"]!);
            Assert.All(((string)sword["opt"]!).Split(','), option => Assert.EndsWith("-4", option));
            Assert.Equal(swordId, (int)receipt["desc"]!["attachList"]![0]!["value"]!);
            Assert.Single(await GmInbox(http, session), mail => (int?)mail?["aID"] == selector);
        }

        await using var restarted = fixture.Start(draw: upper => upper - 1);
        using var client = restarted.CreateClient();
        var admin = Admin(restarted);
        var resumed = await admin.OpenSelectedGameSessionAsync();
        Assert.True(JsonNode.DeepEquals(receipt, await Send(client, resumed, request)));
        Assert.Single((await Read(admin, resumed)).Items, item => item.InstanceId == serial && item.ItemId == swordId);
        var staged = (await admin.ExecuteAsync(resumed.Binding, (account, _) => new[]
        {
            InventoryChanges.Add(account, 2418, 307, 1, 1).Single().InstanceId,
        }))![0];
        var fromInventory = await Send(client, resumed,
            $"UseItem?itemType=307&isn={staged}&cnt=1&pickItemID=601&cKey=sword-from-inventory");
        var newSword = Assert.Single(fromInventory["desc"]!["updateItemList"]!.AsArray(),
            row => (long)row!["isn"]! != staged)!;
        Assert.Equal(700000002, (int)newSword["id"]!);
        Assert.Equal(1, (int)newSword["enLv"]!);
        Assert.EndsWith("-6", (string)newSword["opt"]!);
        Assert.DoesNotContain((await Read(admin, resumed)).Items, item => item.InstanceId == staged);
        Assert.Contains((await Read(admin, resumed)).Items, item => item.InstanceId == serial);
    }

    [Fact]
    public async Task UniformPackageKeepsItsRewardMailsOnFailedBatchAndAltersOwnershipOnce()
    {
        const int package = 5002;
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var state = await Read(accounts, session);
        var gm = server.Services.GetRequiredService<GameMasterDelivery>();
        Assert.Equal(GrantRoute.Package, await gm.GrantAsync(state.Id, state.Generation, package));
        var product = Assert.Single(await GmInbox(http, session), row => (int?)row?["aID"] == package)!;
        var takePackage = $"AcquireMailItem?mailNo={product["no"]}&chosenType=2&cKey=uniform-package";
        var posted = await Send(http, session, takePackage);
        Assert.Equal(3, posted["desc"]!["newMailList"]!.AsArray().Count(row => (int?)row?["type"] == 700));

        const string batch = "AcquireMailItems?category=2&includeEnergy=1&cKey=uniform-package-contents";
        var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER phase52_uniform_fixture_failure BEFORE INSERT ON HeroGrowthReceipts
                BEGIN SELECT RAISE(ABORT, 'phase52 fixture failure'); END
                """);
        await Send(http, session, batch, status: HttpStatusCode.BadRequest);
        Assert.Equal(3, (await GmInbox(http, session)).Count(row => (int?)row?["aType"] == 700));
        Assert.True(JsonNode.DeepEquals(
            Saved(state, "costumeInfo"), Saved(await Read(accounts, session), "costumeInfo")));
        await using (var db = await dbFactory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER phase52_uniform_fixture_failure");

        var claimed = await Send(http, session, batch);
        Assert.Equal(new[] { 10100013, 10200013, 10300013 }, claimed["desc"]!["newCostume"]!.AsArray()
            .Select(row => (int)row!["cosID"]!).Order());
        Assert.True(JsonNode.DeepEquals(claimed, await Send(http, session, batch)));
        Assert.DoesNotContain(await GmInbox(http, session), row => (int?)row?["aType"] == 700);
        Assert.True(JsonNode.DeepEquals(posted, await Send(http, session, takePackage)));
    }

    [Fact]
    public async Task HeroSupplyInInventoryRollsAndConsumesWithoutChangingItsSavedReceipt()
    {
        const int supply = 1015;
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start(draw: _ => 0);
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var catalogue = server.Services.GetRequiredService<ItemPackageContent>();
        var pick = catalogue.Draws[supply][0];
        Assert.Equal(200, pick.Type);
        var serial = (await accounts.ExecuteAsync(session.Binding, (account, _) => new[]
        {
            InventoryChanges.Add(account, supply, 300, 1, 1).Single().InstanceId,
        }))![0];
        var request = $"UseItem?isn={serial}&itemType=300&cnt=1&cKey=phase52-hero-supply";
        var opened = await Send(http, session, request);
        Assert.Equal(0L, (long)opened["desc"]!["itemQty"]!);
        Assert.Equal(pick.Value, (int)Assert.Single(opened["desc"]!["newHeroList"]!.AsArray())!["id"]!);
        Assert.Contains((await Read(accounts, session)).Characters, hero => hero.CharacterId == pick.Value);
        Assert.True(JsonNode.DeepEquals(opened, await Send(http, session, request)));
    }
}

public sealed partial class ShopWebTests
{
    [Fact]
    public async Task NestedProductSnapshotSurvivesRestartAndKeepsEachSelectorIndependent()
    {
        const int goods = 62605, childPackage = 5014, selector = 2423;
        var path = TestDirectory();
        var clock = new ShopClock();
        try
        {
            await using (var configure = new Host(path, clock))
            {
                var shop = configure.Services.GetRequiredService<LocalShopConfiguration>();
                shop.SetContents(goods, shop.Pending().Revision, [new(103, childPackage, 1), new(307, selector, 2)]);
            }

            GameSession session;
            long productNo;
            await using (var server = new Host(path, clock))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                var accountId = await accounts.CreateAsync("Nested product account");
                await accounts.SelectAsync(accountId);
                session = await accounts.OpenSelectedGameSessionAsync();
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    ShopPoints.SetBalance(account, 10_000);
                    return new JsonObject();
                });
                await Send(client, session, $"BuyGoods?goodsID={goods}&guID=0&cKey=nested-product-buy");
                var mail = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
                var product = Assert.Single(mail, row => (int?)row?["mNo"] == goods)!;
                Assert.Null(product["nestedContents"]);
                productNo = (long)product["no"]!;
            }

            await using var restarted = new Host(path, clock);
            using var http = restarted.CreateClient();
            var request = $"AcquireMailItem?mailNo={productNo}&chosenType=2&cKey=nested-product-claim";
            var opened = await Send(http, session, request);
            Assert.Equal(2, (int)Assert.Single(opened["desc"]!["newMailList"]!.AsArray(),
                row => (int?)row?["id"] == selector)!["qty"]!);
            var listed = (await Send(http, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            var child = Assert.Single(listed, row => (int?)row?["aID"] == childPackage && (int?)row?["aType"] == 103)!;
            Assert.Null(child["nestedContents"]);
            var selectors = listed.Where(row => (int?)row?["aID"] == selector).ToArray();
            Assert.Equal(2, selectors.Length);
            Assert.All(selectors, row => Assert.Equal(1, (int)row!["aQty"]!));
            var childOpen = await Send(http, session, $"AcquireMailItem?mailNo={child["no"]}&chosenType=2&cKey=child-package");
            Assert.Equal(childPackage, (int)childOpen["desc"]!["packageID"]!);
            Assert.NotEmpty(childOpen["desc"]!["newMailList"]!.AsArray());
            Assert.True(JsonNode.DeepEquals(opened, await Send(http, session, request)));
        }
        finally { RemoveDirectory(path); }
    }
}
