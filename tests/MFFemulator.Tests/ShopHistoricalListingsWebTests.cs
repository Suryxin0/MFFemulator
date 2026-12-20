using System.Text.Json.Nodes;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Server.Catalog;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class ShopWebTests
{
    [Fact]
    public async Task AnUnconditionalHistoricalPackageCanBeListedWithoutEnablingItsFormerEvents()
    {
        const string buy = "BuyGoods?goodsID=90470&cKey=historical-package";
        var path = TestDirectory();
        var clock = new ShopClock();
        string oldVersion;
        try
        {
            await using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                await admin.CreateAsync("Historical package");
                var session = await admin.OpenSelectedGameSessionAsync();
                var catalog = await Send(client, session, "GetGoodsList?", compressed: true);
                Assert.DoesNotContain(catalog["desc"]!["goodsList"]!.AsArray(), row => (int?)row?["id"] == 90470);
                oldVersion = (string)catalog["desc"]!["shopVersion"]!;
                await Send(client, session, buy, expectedError: 1);
                await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    account.Balances.Single(balance => balance.Resource == "gcashFree").Amount = 4_000;
                    return new JsonObject();
                });
                var settings = host.Services.GetRequiredService<LocalShopConfiguration>();
                Assert.Contains(90470, settings.Entries);
                Assert.Contains(350004, settings.Entries);
                Assert.DoesNotContain(90496, settings.Entries);
                Assert.DoesNotContain(30036082, settings.Entries);
                settings.SetListing(90470, settings.Pending().Revision, true);
            }

            await using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var session = await host.Services.GetRequiredService<AccountAdministration>().OpenSelectedGameSessionAsync();
                var catalog = await Send(client, session, $"GetGoodsList?shopVersion={oldVersion}", compressed: true);
                Assert.NotEqual(oldVersion, (string)catalog["desc"]!["shopVersion"]!);
                Assert.Contains(catalog["desc"]!["goodsList"]!.AsArray(), row => (int?)row?["id"] == 90470);
                Assert.Contains(catalog["desc"]!["shopMenu"]!.AsArray(), row => (int?)row?["smid"] == 10301);
                Assert.DoesNotContain(catalog["desc"]!["goodsList"]!.AsArray(), row => (int?)row?["id"] is 90496 or 350004);
                var purchase = await Send(client, session, buy);
                Assert.Equal(1_000, Amount(purchase, "gcashFree"));
                Assert.Equal(1, ItemQuantity(purchase, 6917));
                Assert.True(JsonNode.DeepEquals(purchase, await Send(client, session, buy)));
            }
        }
        finally { RemoveDirectory(path); }
    }
}
