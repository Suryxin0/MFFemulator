using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Server.Catalog;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class ShopWebTests
{
    [Fact]
    public async Task ManagementChangesRefreshTheGameCatalogAndPreservePurchasedPackages()
    {
        const int packageGoods = 62605;
        const string marksBuy = "BuyGoods?goodsID=30030&purchseQty=1&cKey=before-hide";
        const string bundleBuy = "BuyGoods?goodsID=62605&purchseQty=1&cKey=before-package-edit";
        var path = TestDirectory();
        var clock = new ShopClock { Now = BeforeReset.AddDays(2) };
        try
        {
            long accountId;
            int expiredUniform;
            string defaultVersion;
            JsonObject boughtMarks;
            using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
                var services = host.Services;
                var admin = services.GetRequiredService<AccountAdministration>();
                var shop = services.GetRequiredService<LocalShopConfiguration>();
                accountId = await admin.CreateAsync("Shop configuration");
                await admin.ExecuteManagementAsync(accountId, "fixture", (account, _) =>
                {
                    account.Balances.Single(balance => balance.Resource == "gcashFree").Amount = 1000;
                    ShopPoints.SetBalance(account, 2500);
                    return new GameMasterMutation<bool>(true, "");
                });
                var session = await admin.OpenSelectedGameSessionAsync();
                defaultVersion = shop.Catalog.Version;
                expiredUniform = shop.Entries.Values.First(row => row.Category == 7 && row.Ends != 0 &&
                    !row.IsOpen(clock.Now.ToUnixTimeSeconds())).Id;
                boughtMarks = await Send(client, session, marksBuy);
                await Send(client, session, bundleBuy);

                var stale = await client.GetStringAsync($"/ShopCatalog?id={packageGoods}");
                Assert.Contains("组合包发货", stale);
                await Edit(client, "Listing", AgentMarks, "publication", "Hidden");
                await Edit(client, "Listing", expiredUniform, "publication", "Listed");
                await Edit(client, "Package", packageGoods, "contents", "100, 2147483647, 1");
                Assert.Null(shop.Pending().Goods.GetValueOrDefault(packageGoods));
                await Edit(client, "Package", packageGoods, "contents", "3, 0, 157", stale);
                Assert.Null(shop.Pending().Goods.GetValueOrDefault(packageGoods));
                await Edit(client, "Package", packageGoods, "contents", "3, 0, 157");
                Assert.Equal(157, Assert.Single(shop.Pending().Goods[packageGoods].Contents!).Quantity);
                Assert.Contains("有变更待重启", await client.GetStringAsync($"/ShopCatalog?id={packageGoods}"));
                Assert.Equal(defaultVersion, shop.Catalog.Version);
                Assert.Empty(shop.Active.Goods);
            }

            using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
                var services = host.Services;
                var shop = services.GetRequiredService<LocalShopConfiguration>();
                var admin = services.GetRequiredService<AccountAdministration>();
                var session = await admin.OpenSelectedGameSessionAsync();
                Assert.NotEqual(defaultVersion, shop.Catalog.Version);
                Assert.True(shop.Uniforms.Goods[expiredUniform].IsOpen(clock.Now.ToUnixTimeSeconds()));
                var refreshed = (await Send(client, session, $"GetGoodsList?shopVersion={defaultVersion}", compressed: true))["desc"]!;
                Assert.DoesNotContain(refreshed["goodsList"]!.AsArray(), row => (int?)row?["id"] == AgentMarks);
                Assert.Equal(0, (long)refreshed["goodsList"]!.AsArray()
                    .Single(row => (int?)row?["id"] == expiredUniform)!["st"]!);
                Assert.True(JsonNode.DeepEquals(boughtMarks, await Send(client, session, marksBuy)));
                var balanceBefore = (await admin.ReadGameMasterStateAsync(accountId))!.Balances["gcashFree"];
                await Send(client, session, "BuyGoods?goodsID=30030&purchseQty=1&cKey=after-hide", expectedError: 1);
                Assert.Equal(balanceBefore, (await admin.ReadGameMasterStateAsync(accountId))!.Balances["gcashFree"]);

                var firstOrder = await SingleProduct(client, session);
                await Send(client, session, "BuyGoods?goodsID=62605&purchseQty=1&cKey=after-package-edit");
                var newOrder = (await Products(client, session)).Single(row => !JsonNode.DeepEquals(row["no"], firstOrder["no"]));
                var original = await Send(client, session, $"AcquireMailItem?mailNo={firstOrder["no"]}&chosenType=2&cKey=old-order");
                var changed = await Send(client, session, $"AcquireMailItem?mailNo={newOrder["no"]}&chosenType=2&cKey=new-order");
                Assert.DoesNotContain(original["desc"]!["newMailList"]!.AsArray(),
                    row => (int?)row?["type"] == 3 && (int?)row?["qty"] == 157);
                var reward = Assert.Single(changed["desc"]!["newMailList"]!.AsArray());
                Assert.Equal(3, (int)reward!["type"]!);
                Assert.Equal(157, (int)reward["qty"]!);
                var gift = Assert.Single((await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray(),
                    row => (int?)row?["aType"] == 3 && (int?)row?["aQty"] == 157);
                var coins = (await admin.ReadGameMasterStateAsync(accountId))!.Balances["gcoin"];
                await Send(client, session, $"AcquireMailItem?mailNo={gift!["no"]}&chosenType=2&cKey=changed-gift");
                Assert.Equal(coins + 157, (await admin.ReadGameMasterStateAsync(accountId))!.Balances["gcoin"]);

                await Edit(client, "Listing", AgentMarks, "publication", "Default");
                await Edit(client, "Listing", expiredUniform, "publication", "Default");
                await Edit(client, "Package", packageGoods, "restore", "true");
                Assert.Empty(shop.Pending().Goods);
            }

            using var restored = new Host(path, clock);
            var restoredShop = restored.Services.GetRequiredService<LocalShopConfiguration>();
            Assert.Equal(defaultVersion, restoredShop.Catalog.Version);
            Assert.Empty(restoredShop.Active.Goods);
            Assert.Equal(restoredShop.Entries[packageGoods].Package!, restoredShop.Redemption.Offers[packageGoods].Rewards);
        }
        finally { RemoveDirectory(path); }

        static async Task Edit(HttpClient client, string handler, int id, string key, string value, string? html = null)
        {
            html ??= await client.GetStringAsync($"/ShopCatalog?id={id}");
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Field(html, "__RequestVerificationToken"),
                ["revision"] = Field(html, "revision"),
                ["id"] = id.ToString(),
                ["pageNumber"] = "1",
                [key] = value,
            });
            using var response = await client.PostAsync($"/ShopCatalog?handler={handler}", form);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        }

        static async Task<JsonObject[]> Products(HttpClient client, GameSession session) =>
            (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray().OfType<JsonObject>()
                .Where(row => (int?)row["sType"] == 30 && (int?)row["mNo"] == packageGoods).ToArray();

        static async Task<JsonObject> SingleProduct(HttpClient client, GameSession session) => Assert.Single(await Products(client, session));
    }

    [Fact]
    public async Task DisabledDispatchGoodsAreRemovedFromTheExistingAndRefreshedRotation()
    {
        var path = TestDirectory();
        var clock = new ShopClock();
        try
        {
            int goods;
            long version;
            int count;
            using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                await admin.CreateAsync("Dispatch listing");
                var session = await admin.OpenSelectedGameSessionAsync();
                var store = (await Send(client, session, "DementionStoreInfo?"))["desc"]!;
                version = (long)store["storeVersion"]!;
                count = store["storeItemList"]!.AsArray().Count;
                goods = (int)store["storeItemList"]![0]!;
                var config = host.Services.GetRequiredService<LocalShopConfiguration>();
                Assert.Equal(LocalShopConfiguration.DispatchCategory, config.Entries[goods].Category);
                config.SetListing(goods, config.Pending().Revision, listed: false);
                Assert.True(config.IsDispatchListed(goods));
            }

            using var reopened = new Host(path, clock);
            using var game = reopened.CreateClient();
            var account = await reopened.Services.GetRequiredService<AccountAdministration>().OpenSelectedGameSessionAsync();
            var filtered = (await Send(game, account, "DementionStoreInfo?"))["desc"]!;
            Assert.Equal(version, (long)filtered["storeVersion"]!);
            Assert.Equal(count - 1, filtered["storeItemList"]!.AsArray().Count);
            Assert.DoesNotContain(filtered["storeItemList"]!.AsArray(), row => (int?)row == goods);
            await Send(game, account, $"BuyShieldGoods?goodsID={goods}&storeVersion={version}&specialItem=0&cKey=off-sale",
                expectedError: 1);
            var refreshed = (await Send(game, account, "ChangeShieldGoodsList?useToken=0&cKey=rotate-visible"))["desc"]!;
            Assert.Equal(count, refreshed["storeItemList"]!.AsArray().Count);
            Assert.DoesNotContain(refreshed["storeItemList"]!.AsArray(), row => (int?)row == goods);
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task NativeShopOrdersDeliverEachOfTheirOriginalItemChoices()
    {
        const int goods = 62609;
        const int materialSelector = 2258;
        const int material = 1130001;
        var path = TestDirectory();
        var clock = new ShopClock { Now = BeforeReset.AddDays(2) };
        try
        {
            using var host = new Host(path, clock);
            using var client = host.CreateClient();
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            var accountId = await admin.CreateAsync("Selector package");
            await admin.ExecuteManagementAsync(accountId, "fixture", (account, _) =>
            {
                ShopPoints.SetBalance(account, 3000);
                return new GameMasterMutation<bool>(true, "");
            });
            var session = await admin.OpenSelectedGameSessionAsync();
            var before = (await admin.ReadGameMasterStateAsync(accountId))!.Items
                .Where(item => item.ItemId == material).Sum(item => item.Quantity);
            var purchased = await Send(client, session, $"BuyGoods?goodsID={goods}&cKey=selector-package");
            Assert.Equal(1001, ItemQuantity(purchased, 365));
            var mail = await MailRows(client, session);
            var order = Assert.Single(mail, row => (int?)row?["sType"] == 30 && (int?)row?["mNo"] == goods)!;
            var opened = await Send(client, session, $"AcquireMailItem?mailNo={order["no"]}&chosenType=2&cKey=open-order");
            Assert.Equal(3, opened["desc"]!["newMailList"]!.AsArray().Count(row =>
                (int?)row?["type"] == 307 && (int?)row?["id"] == materialSelector));

            var selectors = (await MailRows(client, session)).Where(row => (int?)row?["aType"] == 307 &&
                (int?)row?["aID"] == materialSelector).ToArray();
            Assert.Equal(3, selectors.Length);
            var chose = $"AcquireMailItem?mailNo={selectors[0]!["no"]}&chosenType=2&pickItemID={material}&cKey=picked";
            var claimed = await Send(client, session, chose);
            Assert.True(JsonNode.DeepEquals(claimed, await Send(client, session, chose)));
            Assert.Equal(before + 1, (await admin.ReadGameMasterStateAsync(accountId))!.Items
                .Where(item => item.ItemId == material).Sum(item => item.Quantity));
            Assert.Equal(2, (await MailRows(client, session)).Count(row => (int?)row?["aType"] == 307 &&
                (int?)row?["aID"] == materialSelector));
        }
        finally { RemoveDirectory(path); }
    }

    private static async Task<JsonArray> MailRows(HttpClient client, GameSession session) =>
        (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
}
