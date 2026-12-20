using System.Text.Json.Nodes;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class ShopWebTests
{
    [Fact]
    public async Task FreeEnergyUsesTheCatalogTimerAndSavesItsReceiptAcrossAccountsAndRestarts()
    {
        const int energyOffer = 20001;
        const string claim = "BuyGoods?goodsID=20001&freePurchase=1&guID=0&cKey=energy-free";
        var path = TestDirectory();
        var clock = new ShopClock();
        var claimedAt = clock.Now.ToUnixTimeSeconds();
        long account;
        JsonObject receipt;

        try
        {
            await using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                account = await admin.CreateAsync("Timed free shop A");
                var session = await admin.OpenSelectedGameSessionAsync();
                var login = await Send(client, session, "Login2?", compressed: true);
                var energy = Amount(login, "ge");
                var crystals = Amount(login, "gcashFree");
                var catalog = await Send(client, session, "GetGoodsList?", compressed: true);
                var row = Assert.Single(catalog["desc"]!["goodsList"]!.AsArray(), row => (int?)row?["id"] == energyOffer)!;
                Assert.Equal(1, (int)row["fB"]!);
                Assert.Equal(86400, (int)row["fBT"]!);
                Assert.Empty(catalog["desc"]!["fpi"]!.AsArray());
                Assert.Empty(login["desc"]!["fpi"]!.AsArray());

                var retries = await Task.WhenAll(Send(client, session, claim), Send(client, session, claim));
                receipt = retries[0];
                Assert.True(JsonNode.DeepEquals(receipt, retries[1]));
                Assert.Equal(120, (int)receipt["desc"]!["acquiredEnergy"]!);
                Assert.Equal(energy + 120, Amount(receipt, "ge"));
                Assert.Equal(crystals, Amount(receipt, "gcashFree"));
                Assert.Equal(claimedAt + 86400, FreeDeadline(receipt, energyOffer));
                await Send(client, session, claim + "-different", expectedError: 1);
                var cached = (string)catalog["desc"]!["shopVersion"]!;
                var refresh = await Send(client, session, $"GetGoodsList?shopVersion={cached}", compressed: true);
                Assert.Null(refresh["desc"]!["goodsList"]);
                Assert.Equal(claimedAt + 86400, FreeDeadline(refresh, energyOffer));

                var other = await admin.CreateAsync("Timed free shop B");
                await admin.SelectAsync(other);
                var independent = await admin.OpenSelectedGameSessionAsync();
                Assert.Empty((await Send(client, independent, "Login2?", compressed: true))["desc"]!["fpi"]!.AsArray());
                Assert.Equal(energy + 120, Amount(await Send(client, independent, claim), "ge"));
            }

            await using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                await admin.SelectAsync(account);
                var reopened = await admin.OpenSelectedGameSessionAsync();
                Assert.True(JsonNode.DeepEquals(receipt, await Send(client, reopened, claim)));
                Assert.Equal(claimedAt + 86400,
                    FreeDeadline(await Send(client, reopened, "Login2?", compressed: true), energyOffer));
                clock.Now = DateTimeOffset.FromUnixTimeSeconds(claimedAt + 86400);
                var renewed = await Send(client, reopened, claim + "-renewed");
                Assert.Equal(claimedAt + 2 * 86400, FreeDeadline(renewed, energyOffer));
                Assert.Equal(Amount(receipt, "ge") + 120, Amount(renewed, "ge"));
                Assert.Equal(Amount(receipt, "gcashFree"), Amount(renewed, "gcashFree"));
                var late = await Send(client, reopened, claim);
                Assert.Equal(FreeDeadline(renewed, energyOffer), FreeDeadline(late, energyOffer));
                Assert.Equal(Amount(receipt, "ge"), Amount(late, "ge"));
                var recorded = (await admin.LoadGameAccountAsync(reopened.Binding))!;
                Assert.Equal(Amount(renewed, "ge"), recorded.Balances.Single(balance => balance.Resource == "ge").Amount);
            }
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task OneTimeFreeGrootOfferUsesItsGoodsLimitAndDoesNotSpendSupportTokens()
    {
        const int grootOffer = 200079;
        const int grootFragments = 1000011;
        const string claim = "BuyGoods?goodsID=200079&freePurchase=1&guID=0&cKey=groot-free";
        var path = TestDirectory();
        try
        {
            await using var host = new Host(path, new ShopClock());
            using var client = host.CreateClient();
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            await admin.CreateAsync("Free support offer");
            var session = await admin.OpenSelectedGameSessionAsync();
            await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                var fragment = account.Progress.Single(x => x.Name == "accountInfo");
                var profile = JsonNode.Parse(fragment.ValueJson)!.AsObject();
                profile["chaoticStone"] = 75;
                fragment.ValueJson = profile.ToJsonString();
                return new JsonObject();
            });
            var purchase = await Send(client, session, claim);
            Assert.True(JsonNode.DeepEquals(purchase, await Send(client, session, claim)));
            Assert.Equal(0, FreeDeadline(purchase, grootOffer));
            Assert.Equal(1, Count(purchase, "pll", grootOffer));
            Assert.Equal(75, (int)purchase["desc"]!["chaoticStone"]!);
            var reward = Assert.Single(purchase["desc"]!["attachedItemList"]!.AsArray())!;
            Assert.Equal(grootFragments, (int)reward["value"]!);
            Assert.Equal(10, (int)reward["qty"]!);
            await Send(client, session, claim + "-different", expectedError: 1);
            var account = (await admin.LoadGameAccountAsync(session.Binding))!;
            Assert.Equal(10, account.Items.Single(item => item.ItemId == grootFragments).Quantity);
        }
        finally { RemoveDirectory(path); }
    }

    private static long FreeDeadline(JsonObject reply, int goods) =>
        (long?)reply["desc"]!["fpi"]!.AsArray().SingleOrDefault(row => (int?)row?["goodsID"] == goods)?["nextTime"] ?? 0;
}
