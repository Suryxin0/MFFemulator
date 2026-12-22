using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task Phase56DiceLobbyProjectsTheActiveEventAndPreservesSavedStateWithoutWritingDefaults()
    {
        const long start = 1797260400;
        const long end = 1797865199;
        const string field = "userEventDiceGameInfo";
        const string view = "GetEventDiceGameInfo?eventID=9663&cKey=dice-lobby";
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.FromUnixTimeSeconds(start - 1));
        await using var server = fixture.Start(clock);
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        Assert.Equal(0, (int)(await Send(http, session, "Login2"))["desc"]![field]!["eventNo"]!);

        clock.Now = clock.Now.AddSeconds(1);
        var fresh = (await Send(http, session, view))["desc"]!;
        Assert.Equal(9663, (int)fresh[field]!["eventNo"]!);
        Assert.Equal(24, (int)fresh[field]!["eventGroupID"]!);
        Assert.Equal(1, (int)fresh[field]!["heroLocation"]!);
        Assert.Equal(9, (int)fresh[field]!["villainLocation"]!);
        Assert.Empty(fresh["achievement"]!.AsArray());
        Assert.Empty(fresh[field]!["heroFinishRewardList"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(fresh[field], (await Send(http, session, "Login2"))["desc"]![field]));
        Assert.DoesNotContain((await Read(accounts, session)).Progress, row => row.Name == field);

        var saved = fresh[field]!.DeepClone();
        saved["heroLocation"] = 7;
        saved["extension"] = "preserve";
        await accounts.ExecuteAsync(session.Binding, (account, _) =>
        {
            account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = field, ValueJson = saved.ToJsonString() });
            return new JsonObject();
        });
        clock.Now = DateTimeOffset.FromUnixTimeSeconds(end);
        Assert.True(JsonNode.DeepEquals(saved, (await Send(http, session, view))["desc"]![field]));
        var otherId = await accounts.CreateAsync("Other event dice board");
        await accounts.SelectAsync(otherId);
        var other = await accounts.OpenSelectedGameSessionAsync();
        Assert.True(JsonNode.DeepEquals(fresh[field], (await Send(http, other, view))["desc"]![field]));

        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(0, (int)(await Send(http, session, "Login2"))["desc"]![field]!["eventNo"]!);
        Assert.True(JsonNode.DeepEquals(saved, Saved(await Read(accounts, session), field)));
    }

    [Fact]
    public async Task Phase56EventExchangeSpendsActualTokensWithinTheOfferWindowAndCanOpenTheTierFourPackage()
    {
        const long start = 1795532400;
        const long end = 1797606000;
        const int goldGoods = 60122673;
        const string exchange = "BuyGoods?goodsID=60122673&cKey=event-exchange-gold";
        const string tierFour = "BuyGoods?goodsID=60122669&cKey=event-exchange-tier4";
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.FromUnixTimeSeconds(start - 1));
        long beforeGold;
        long packageSerial;
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var items = server.Services.GetRequiredService<ItemIndexContent>();
            var token = items.Items.Single(row => row.ItemId == 447);
            beforeGold = (await Read(accounts, session)).Balances.Single(row => row.Resource == "gcoin").Amount;
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                InventoryChanges.Add(account, token.ItemId, token.ItemType, token.MaxStack, 330);
                return new JsonObject();
            });
            var catalog = (await Send(http, session, "GetGoodsList"))["desc"]!["goodsList"]!.AsArray();
            Assert.Equal(new[] { 60122669, 60122670, 60122671, 60122672, 60122673 },
                catalog.Where(row => (int?)row?["cate"] == 12).Select(row => (int)row!["id"]!).ToArray());
            var offer = catalog.Single(row => (int?)row?["id"] == goldGoods)!;
            Assert.Equal(start, (long)offer["st"]!);
            Assert.Equal(end, (long)offer["et"]!);
            await Send(http, session, exchange, error: 1);

            // Redeem after the mission period ended, while the listed prices remain valid.
            clock.Now = DateTimeOffset.FromUnixTimeSeconds(end - 1);
            var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER phase56_event_exchange_abort BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'fixture'); END
                    """);
            await Send(http, session, exchange, HttpStatusCode.BadRequest);
            Assert.Equal(beforeGold, (await Read(accounts, session)).Balances.Single(row => row.Resource == "gcoin").Amount);
            Assert.Equal(330L, (await Read(accounts, session)).Items.Single(row => row.ItemId == 447).Quantity);
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER phase56_event_exchange_abort");

            await Send(http, session, exchange);
            await Send(http, session, exchange + "-second");
            var product = (await Send(http, session, tierFour))["desc"]!;
            var package = Assert.Single(product["updateItemList"]!.AsArray(), row => (int?)row?["id"] == 17206)!;
            packageSerial = (long)package["isn"]!;
            var late = (await Send(http, session, exchange))["desc"]!;
            Assert.Equal(beforeGold + 2_000_000, (long)late["ugi"]!["gcoin"]!);
            Assert.Equal(2, (int)late["purchaseCount"]!);
            Assert.Equal(0, (int)Assert.Single(late["updateItemList"]!.AsArray(), row => (int?)row?["id"] == 447)!["qty"]!);
            Assert.DoesNotContain((await Read(accounts, session)).Items, row => row.ItemId == 447);
        }

        clock.Now = DateTimeOffset.FromUnixTimeSeconds(end);
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            await Send(http, session, exchange + "-expired", error: 1);
            var replay = (await Send(http, session, exchange))["desc"]!;
            Assert.Equal(beforeGold + 2_000_000, (long)replay["ugi"]!["gcoin"]!);
            var opened = (await Send(http, session, $"UseItem?itemType=400&isn={packageSerial}&cnt=1&cKey=event-exchange-open"))["desc"]!;
            Assert.Equal(0, (int)opened["itemQty"]!);
            var mail = (await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray();
            var select = Assert.Single(mail, row => (int?)row?["aID"] == 16181)!;
            var claimed = (await Send(http, session,
                $"AcquireMailItem?mailNo={select["no"]}&chosenType=0&pickItemID=1021246&cKey=event-exchange-choose"))["desc"]!;
            var hero = Assert.Single(claimed["newHeroList"]!.AsArray())!;
            Assert.Equal(80, (int)hero["lv"]!);
            Assert.Equal(12, (int)hero["pg"]!);
            Assert.DoesNotContain((await Read(accounts, session)).Items, row => row.ItemId == 17206);
        }
    }
}
