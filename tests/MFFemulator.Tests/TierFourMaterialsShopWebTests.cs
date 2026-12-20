using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class ShopWebTests
{
    [Fact]
    public async Task TierFourPointPacksDeliverSeparateBookChoicesAndFundAnUpgrade()
    {
        const int smallPack = 62610;
        const int largePack = 62611;
        const int bookSelector = 2340;
        const int powerBook = 1320001;
        const int energyBook = 1320002;
        const string smallPurchase = "BuyGoods?goodsID=62610&cKey=tier-four-small";
        const string largePurchase = "BuyGoods?goodsID=62611&purchseQty=2&cKey=tier-four-large";
        var directory = TestDirectory();
        var clock = new ShopClock { Now = new(2026, 12, 20, 3, 0, 0, TimeSpan.Zero) };
        var receipts = new Dictionary<string, JsonObject>();
        try
        {
            long accountId;
            GameSession session;
            string bookClaim;
            await using (var host = new Host(directory, clock))
            using (var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }))
            {
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                accountId = await admin.CreateAsync("Four-tier materials");
                session = await admin.OpenSelectedGameSessionAsync();
                var page = await client.GetStringAsync("/Shop");
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = Field(page, "__RequestVerificationToken"),
                    ["requestId"] = Field(page, "requestId"),
                    ["accountId"] = accountId.ToString(),
                    ["generation"] = session.Binding.Generation.ToString(),
                    ["amount"] = "200.00",
                });
                using var funded = await client.PostAsync("/Shop?handler=SetPoints", form);
                Assert.Equal(HttpStatusCode.Redirect, funded.StatusCode);

                // Seed the hero prerequisites. All books, upgrade materials and gold come from the products.
                var heroGrowth = host.Services.GetRequiredService<HeroGrowthContent>();
                var equipment = host.Services.GetRequiredService<EquipmentContent>();
                await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    var detail = heroGrowth.Summons[2].Hero.DeepClone().AsObject();
                    foreach (var name in new[] { "id", "lv", "exp" }) detail.Remove(name);
                    detail["grade"] = 6;
                    detail["aLv"] = 6;
                    detail["pg"] = 12;
                    detail["mLv"] = 80;
                    detail["psp"] = 0;
                    detail["rpup"] = 0;
                    detail["skill"] = new JsonArray(100020110, 100020210, 100020310, 100023101, 100020510, 100022610);
                    var maxGear = equipment.Equipment.Values.Where(row => row.Group == 2 && row.Rank == 30)
                        .ToDictionary(row => row.Slot, row => row.Id);
                    foreach (var gear in detail["equipments"]!.AsArray())
                        gear!["id"] = maxGear[(int)gear["type"]!];
                    account.Characters.RemoveAll(hero => (int?)JsonNode.Parse(hero.DetailsJson)?["gid"] == 2);
                    account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = 1000236,
                        Level = 80, DetailsJson = detail.ToJsonString() });
                    account.Items.RemoveAll(item => item.ItemType is 132 or 133);
                    account.Balances.Single(row => row.Resource == "gcoin").Amount = 0;
                    return new JsonObject();
                });
                var before = (await admin.ReadGameMasterStateAsync(accountId))!;
                var goods = (await Send(client, session, "GetGoodsList?", compressed: true))["desc"]!["goodsList"]!.AsArray();
                foreach (var (id, price, package) in new[] { (smallPack, 1999, 17108), (largePack, 7999, 17109) })
                {
                    var row = Assert.Single(goods, item => (int?)item?["id"] == id)!;
                    Assert.Equal(price, (int)row["price"]!);
                    Assert.Equal(365, (int)row["pID"]!);
                    Assert.Equal(103, (int)row["gT"]!);
                    Assert.Equal(package, (int)row["gV"]!);
                    Assert.Equal(2, (int)row["resetT"]!);
                    Assert.Equal(4, (int)row["resetV"]!);
                }

                var small = await Send(client, session, smallPurchase);
                receipts.Add(smallPurchase, small);
                Assert.Equal(18_001, ItemQuantity(small, 365));
                Assert.Equal(20, (int)small["desc"]!["mC"]!);
                var large = await Send(client, session, largePurchase);
                receipts.Add(largePurchase, large);
                Assert.Equal(2_003, ItemQuantity(large, 365));
                Assert.Equal(180, (int)large["desc"]!["mC"]!);
                Assert.True(JsonNode.DeepEquals(small["desc"]!["vip"], large["desc"]!["vip"]));
                Assert.Equal(2, Count(large, "pll", largePack));
                await Send(client, session, "BuyGoods?goodsID=62611&cKey=tier-four-weekly-limit", expectedError: 1);

                var mails = await ListMail(client, session);
                var orders = mails.OfType<JsonObject>().Where(mail => (int?)mail["sType"] == 30).ToArray();
                Assert.Equal(3, orders.Length);
                Assert.All(orders, mail => Assert.Equal(103, (int)mail["aType"]!));
                Assert.DoesNotContain(mails, mail => (int?)mail?["aID"] == bookSelector);
                var store = host.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var db = await store.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync(
                        "CREATE TRIGGER tier_four_fail BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture failure'); END");
                var failed = $"AcquireMailItem?mailNo={orders[0]["no"]}&chosenType=2&cKey=tier-four-delivery";
                await Send(client, session, failed, status: HttpStatusCode.BadRequest);
                Assert.True(JsonNode.DeepEquals(mails, await ListMail(client, session)));
                await using (var db = await store.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER tier_four_fail");

                var choices = new List<long>();
                foreach (var order in orders)
                {
                    var beforeDelivery = (await ListMail(client, session)).Select(mail => (long)mail!["no"]!).ToHashSet();
                    var delivery = $"AcquireMailItem?mailNo={order["no"]}&chosenType=2&cKey=tier-four-delivery";
                    var opened = await Send(client, session, delivery);
                    receipts.Add(delivery, opened);
                    var package = (int)order["aID"]!;
                    var bookCount = package == 17108 ? 1 : 5;
                    Assert.Equal(package, (int)opened["desc"]!["packageID"]!);
                    var posted = opened["desc"]!["newMailList"]!.AsArray();
                    Assert.Equal(5 + bookCount, posted.Count);
                    Assert.Equal(bookCount, posted.Count(item => (int?)item?["type"] == 307 &&
                        (int?)item?["id"] == bookSelector && (int?)item?["qty"] == 1));
                    var gifts = (await ListMail(client, session)).Where(mail => !beforeDelivery.Contains((long)mail!["no"]!)).ToArray();
                    Assert.Equal(5 + bookCount, gifts.Length);
                    foreach (var gift in gifts)
                    {
                        Assert.Equal(1, (int)gift!["sType"]!);
                        if ((int)gift["aType"]! == 307)
                        {
                            Assert.Equal(bookSelector, (int)gift["aID"]!);
                            Assert.Equal(1, (int)gift["aQty"]!);
                            choices.Add((long)gift["no"]!);
                        }
                        else
                            await Send(client, session, $"AcquireMailItem?mailNo={gift["no"]}&chosenType=2&cKey=tier-four-material");
                    }
                }
                Assert.Equal(11, choices.Distinct().Count());
                bookClaim = $"AcquireMailItem?mailNo={choices[^1]}&chosenType=2&pickItemID={energyBook}&cKey=tier-four-book";
                receipts.Add(bookClaim, await Send(client, session, bookClaim));
                foreach (var number in choices.Take(10))
                    await Send(client, session, $"AcquireMailItem?mailNo={number}&chosenType=2&pickItemID={powerBook}&cKey=tier-four-book");

                var fundedGrowth = (await admin.ReadGameMasterStateAsync(accountId))!;
                Assert.Equal(before.Balances["gcoin"] + 22_000_000, fundedGrowth.Balances["gcoin"]);
                Assert.Equal(before.Balances["gcashPay"] + 12_100, fundedGrowth.Balances["gcashPay"]);
                foreach (var (id, quantity) in new[] { (1330001, 4550), (1330002, 9750), (1330003, 8230), (powerBook, 10), (energyBook, 1) })
                    Assert.Equal(quantity, fundedGrowth.Items.Where(item => item.ItemId == id).Sum(item => item.Quantity));
                var serials = fundedGrowth.Items.Where(item => item.ItemId is 1330001 or 1330002 or 1330003 or powerBook)
                    .Select(item => item.InstanceId);
                var selection = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(string.Join(',', serials))));
                var upgrade = $"UpgradeHeroTier?heroGroupID=2&isn={selection}&cKey=tier-four-upgrade";
                var advanced = await Send(client, session, upgrade);
                Assert.Equal(1000246, (long)advanced["desc"]!["hero"]!["id"]!);
                receipts.Add(upgrade, advanced);
            }

            await using var restarted = new Host(directory, clock);
            using var resumed = restarted.CreateClient();
            foreach (var (request, response) in receipts)
                Assert.True(JsonNode.DeepEquals(response, await Send(resumed, session, request)));
            var accounts = restarted.Services.GetRequiredService<AccountAdministration>();
            var saved = (await accounts.ReadGameMasterStateAsync(accountId))!;
            Assert.Equal(2_003, saved.Balances[ShopPoints.Resource]);
            Assert.Equal(17_000_000, saved.Balances["gcoin"]);
            Assert.DoesNotContain(saved.Items, item => item.ItemId == powerBook);
            Assert.Equal(1, Assert.Single(saved.Items, item => item.ItemId == energyBook).Quantity);
            Assert.DoesNotContain(await ListMail(resumed, session), mail => (int?)mail?["aID"] == bookSelector);
            var after = await Send(resumed, session, "Login?", compressed: true);
            Assert.Contains(after["desc"]!["heroList"]!.AsArray(), hero => (long?)hero?["id"] == 1000246);
            Assert.Equal(2, Count(await Send(resumed, session, "Login2?", compressed: true), "pll", largePack));

            var otherId = await accounts.CreateAsync("Separate four-tier account");
            await accounts.SelectAsync(otherId);
            var other = await accounts.OpenSelectedGameSessionAsync();
            await Send(resumed, other, bookClaim, expectedError: 1);
            await Send(resumed, other, smallPurchase, expectedError: 1);
            var otherState = (await accounts.ReadGameMasterStateAsync(otherId))!;
            Assert.DoesNotContain(otherState.Items, item => item.ItemId is powerBook or energyBook);
            Assert.DoesNotContain(await ListMail(resumed, other), mail => (int?)mail?["mNo"] is smallPack or largePack);

            clock.Now = clock.Now.AddDays(7);
            var nextWeek = await Send(resumed, session, "GetGoodsList?", compressed: true);
            Assert.DoesNotContain(nextWeek["desc"]!["pll"]!.AsArray(), count => (int?)count?["goodsID"] is smallPack or largePack);
        }
        finally { RemoveDirectory(directory); }

        static async Task<JsonArray> ListMail(HttpClient client, GameSession session) =>
            (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
    }
}
