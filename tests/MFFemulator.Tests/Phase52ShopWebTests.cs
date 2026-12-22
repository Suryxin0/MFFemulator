using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Server.Protocol;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class ShopWebTests
{
    [Fact]
    public async Task HeroSupplyUsesPublishedSixStarSlotAndReplaysWithoutDrawingAgain()
    {
        const string purchase = "BuyGoods?goodsID=10024&cKey=hero-supply-ten";
        var directory = TestDirectory();
        var clock = new ShopClock();
        JsonObject first;
        int sixStar;
        try
        {
            await using (var setup = new Host(directory, clock))
            {
                var admin = setup.Services.GetRequiredService<AccountAdministration>();
                var account = await admin.CreateAsync("Hero supplies");
                var session = await admin.OpenSelectedGameSessionAsync();
                var catalog = setup.Services.GetRequiredService<ShopCatalog>();
                var ten = catalog.Offers[10024];
                Assert.Equal(681, ten.Candidates!.Count);
                Assert.Equal(1_000_000, ten.Candidates.Sum(row => row.Weight));
                Assert.Equal(227, ten.Guaranteed!.Count);
                Assert.Equal(4406, ten.Guaranteed.Single(row => row.Value == 1000106).Weight);
                var heroes = setup.Services.GetRequiredService<HigherGrowthContent>().Heroes;
                var initial = (await admin.LoadGameAccountAsync(session.Binding))!;
                var owned = initial.Characters.Select(hero => heroes[hero.CharacterId].Group).ToHashSet();
                var fiveStarByGroup = ten.Candidates.Where(row =>
                    heroes[row.Value] is { Tier: 1, Grade: 5 }).ToDictionary(row => heroes[row.Value].Group);
                sixStar = ten.Guaranteed.First(row => !owned.Contains(heroes[row.Value].Group) &&
                    fiveStarByGroup.ContainsKey(heroes[row.Value].Group)).Value;
                var fiveStar = fiveStarByGroup[heroes[sixStar].Group].Value;
                await admin.ExecuteAsync<JsonObject>(session.Binding, (data, _) =>
                {
                    data.Items.Add(new AccountItem
                        { AccountId = account, ItemId = 348, ItemType = 601, InstanceId = 80001234, Quantity = 1, DetailsJson = "{}" });
                    return new JsonObject();
                });
                var probabilities = setup.Services.GetRequiredService<RewardConfiguration>();
                foreach (var (key, hero) in new[] { ("shop:1987", fiveStar), ("shop-guarantee:1987", sixStar) })
                {
                    var view = probabilities.Find(key)!;
                    Assert.Null(probabilities.Update(key, view.EditVersion,
                        view.Pool.Default.Select(row => row.Value == hero ? RewardConfiguration.Million : 0).ToArray()));
                }
            }
            await using (var host = new Host(directory, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                var session = await admin.OpenSelectedGameSessionAsync();
                first = await Send(client, session, purchase);
                var result = first["desc"]!;
                var rows = result["attachList"]!.AsArray();
                Assert.Equal(10, rows.Count);
                Assert.Equal(200, (int)rows[^1]!["type"]!);
                Assert.Equal(sixStar, (int)rows[^1]!["value"]!);
                Assert.Equal(sixStar, (int)Assert.Single(result["newHeroList"]!.AsArray())!["id"]!);
                Assert.Equal(0, ItemQuantity(first, 348));
                var free = await Send(client, session, "BuyGoods?goodsID=10020&freePurchase=1&cKey=hero-supply-free");
                Assert.Single(free["desc"]!["attachList"]!.AsArray());
                Assert.Equal(clock.Now.ToUnixTimeSeconds() + 86400, FreeDeadline(free, 10020));
            }
            await using (var restarted = new Host(directory, clock))
            {
                using var client = restarted.CreateClient();
                var admin = restarted.Services.GetRequiredService<AccountAdministration>();
                var session = await admin.OpenSelectedGameSessionAsync();
                var replay = await Send(client, session, purchase);
                Assert.True(JsonNode.DeepEquals(first["desc"]!["attachList"], replay["desc"]!["attachList"]));
                var saved = (await admin.LoadGameAccountAsync(session.Binding))!;
                Assert.Contains(saved.Characters, hero => hero.CharacterId == sixStar);
                Assert.DoesNotContain(saved.Items, item => item.ItemId == 348 && item.Quantity > 0);
            }
        }
        finally { RemoveDirectory(directory); }
    }

    [Fact]
    public async Task RelayUsesTheOriginalPriceAndAdvancesOnlyAfterDurableProductDelivery()
    {
        const int group = 1451;
        const string stepOne = "BuyGoods?goodsID=30036082&cKey=relay-one";
        const string stepTwo = "BuyGoods?goodsID=30036083&cKey=relay-two";
        var directory = TestDirectory();
        var clock = new ShopClock();
        try
        {
            await using (var host = new Host(directory, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                await admin.CreateAsync("Relay");
                var session = await admin.OpenSelectedGameSessionAsync();
                await Seed(admin, session, host.Services.GetRequiredService<ItemIndexContent>());
                var catalogue = await Send(client, session, "GetGoodsList?", compressed: true);
                Assert.Contains(catalogue["desc"]!["relayGroupList"]!.AsArray(), row => (int?)row == group);
                await Send(client, session, stepTwo, expectedError: 1);
                var first = await Send(client, session, stepOne);
                Assert.Equal(24_500, Amount(first, "gcashFree"));
                Assert.Equal(1, RelayStep(first, group));
                Assert.Equal(1, (int)first["desc"]!["isSendMail"]!);
                Assert.True(JsonNode.DeepEquals(first, await Send(client, session, stepOne)));
            }
            await using (var restarted = new Host(directory, clock))
            {
                using var client = restarted.CreateClient();
                var admin = restarted.Services.GetRequiredService<AccountAdministration>();
                var session = await admin.OpenSelectedGameSessionAsync();
                Assert.Equal(1, RelayStep(await Send(client, session, "Login2?", compressed: true), group));
                var second = await Send(client, session, stepTwo);
                Assert.Equal(23_500, Amount(second, "gcashFree"));
                Assert.Equal(2, RelayStep(second, group));
                Assert.Equal(2, RelayStep(await Send(client, session, stepOne), group));

                var mail = await Send(client, session, "GetMailList?");
                var order = Assert.Single(mail["desc"]!["mailList"]!.AsArray(), row => (int?)row?["mNo"] == 30036082)!;
                var opened = await Send(client, session, $"AcquireMailItem?mailNo={order["no"]}&chosenType=2&cKey=relay-open");
                Assert.Contains(opened["desc"]!["newMailList"]!.AsArray(), row => (int?)row?["id"] == 2160);
            }
        }
        finally { RemoveDirectory(directory); }
    }

    [Fact]
    public async Task SubscriptionActivatesOnProductReceiptAndRenewsWithoutGivingAnExtraDailyReward()
    {
        const string purchase = "BuyGoods?goodsID=50401&cKey=initial-subscription";
        const string claim = "GetTermServiceReward?abilityID=11089&pickID=0&cKey=day-one";
        var directory = TestDirectory();
        var clock = new ShopClock { Now = BeforeReset.AddHours(2) };
        var initial = clock.Now;
        var end = initial.AddDays(28).ToUnixTimeSeconds();
        long id;
        try
        {
            await using (var host = new Host(directory, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                id = await admin.CreateAsync("Subscription");
                await admin.ExecuteManagementAsync(id, "fixture", (account, _) =>
                {
                    ShopPoints.SetBalance(account, 2000);
                    return new GameMasterMutation<bool>(true, "");
                });
                var session = await admin.OpenSelectedGameSessionAsync();
                var result = await Send(client, session, purchase);
                Assert.Equal(1601, ItemQuantity(result, 365));
                await Send(client, session, claim, expectedError: 1);
                Assert.True(JsonNode.DeepEquals(result, await Send(client, session, purchase)));
                var first = await OpenSubscription(client, session, "open-initial");
                Assert.Equal(end, (long)first["desc"]!["newTermService"]![0]!["newAbilityExpireTime"]!);

                var before = Amount(first, "gcashFree");
                var daily = await Send(client, session, claim);
                Assert.Equal(before + 80, Amount(daily, "gcashFree"));
                Assert.True(JsonNode.DeepEquals(daily, await Send(client, session, claim)));
                await Send(client, session, claim + "-new", expectedError: 1);
                await Send(client, session, purchase + "-too-early", expectedError: 1);
            }
            await using (var reopened = new Host(directory, clock))
            {
                using var client = reopened.CreateClient();
                var admin = reopened.Services.GetRequiredService<AccountAdministration>();
                var session = await admin.OpenSelectedGameSessionAsync();
                clock.Now = initial.AddDays(26);
                var expiredDayClaim = await Send(client, session, claim + "-day-26");
                Assert.Equal(2, (int)Term(expiredDayClaim)["uC"]!);
                await Send(client, session, purchase + "-renew");
                var renewal = await OpenSubscription(client, session, "open-renewal");
                Assert.Contains(renewal["desc"]!["newMailList"]!.AsArray(), row =>
                    (int?)row?["type"] == 4 && (int?)row?["qty"] == 25);
                var expectedEnd = initial.AddDays(56).ToUnixTimeSeconds();
                Assert.Equal(expectedEnd, (long)Term(renewal)["expireTime"]!);
                Assert.Equal(expectedEnd, (long)Term(await Send(client, session, claim))["expireTime"]!);
                await Send(client, session, claim + "-same-day", expectedError: 1);
                clock.Now = initial.AddDays(56);
                await Send(client, session, claim + "-after-expiry", expectedError: 1);
                var other = await admin.CreateAsync("Other subscriber");
                await admin.SelectAsync(other);
                await Send(client, await admin.OpenSelectedGameSessionAsync(), claim, expectedError: 1);
            }
        }
        finally { RemoveDirectory(directory); }
    }

    [Fact]
    public async Task ChipTenPullSharesItsLoyaltyAcrossRestartAndAFullMeterGuaranteesOneOfTenSlots()
    {
        const int ordinary = 33000103;
        const int preferred = 33010106;
        const int loyaltyId = 10601;
        const string first = "BuyGoods?goodsID=10330&pAdID=10601&pAdCnt=9&cKey=chip-fill";
        const string next = "BuyGoods?goodsID=10330&pAdID=10601&pAdCnt=10&cKey=chip-preferred";
        var directory = TestDirectory();
        var clock = new ShopClock();
        try
        {
            await using (var host = new Host(directory, clock))
            {
                var services = host.Services;
                var admin = services.GetRequiredService<AccountAdministration>();
                var account = await admin.CreateAsync("Chip ten");
                var session = await admin.OpenSelectedGameSessionAsync();
                var offer = services.GetRequiredService<ShopCatalog>().Offers[10330];
                Assert.Equal(loyaltyId, offer.Loyalty!.Id);
                Assert.Equal(37038, offer.Loyalty.Preferred.Single(r => r.Value == preferred).Weight);
                var probabilities = services.GetRequiredService<RewardConfiguration>();
                SetOnlyOutcome(probabilities, "shop:13887", ordinary);
                await admin.ExecuteAsync<JsonObject>(session.Binding, (data, _) =>
                {
                    data.Items.Add(new AccountItem
                        { AccountId = account, ItemId = 431, ItemType = 601, InstanceId = 80002421, Quantity = 2, DetailsJson = "{}" });
                    data.Progress.Add(new AccountProgress
                        { AccountId = account, Name = "pAd", ValueJson = """[{"id":10601,"count":9,"extra":23}]""" });
                    return new JsonObject();
                });
            }
            await using (var host = new Host(directory, clock))
            {
                using var client = host.CreateClient();
                var session = await host.Services.GetRequiredService<AccountAdministration>().OpenSelectedGameSessionAsync();
                var normal = await Send(client, session, first);
                Assert.Equal(10, (int)Loyalty(normal)["count"]!);
                Assert.Equal(23, (int)Loyalty(normal)["extra"]!);
                Assert.All(normal["desc"]!["attachList"]!.AsArray(), row => Assert.Equal(ordinary, (int)row!["value"]!));
            }
            await using (var restarted = new Host(directory, clock))
            {
                using var client = restarted.CreateClient();
                var session = await restarted.Services.GetRequiredService<AccountAdministration>().OpenSelectedGameSessionAsync();
                var premium = await Send(client, session, next);
                Assert.Equal(0, (int)Loyalty(premium)["count"]!);
                Assert.Equal(10, premium["desc"]!["attachList"]!.AsArray().Count);
                Assert.Single(premium["desc"]!["attachList"]!.AsArray(), row => (int?)row?["value"] == preferred);
                Assert.Equal(preferred, (int)Assert.Single(premium["desc"]!["attachTeamBuffList"]!.AsArray())!["id"]!);
                Assert.Equal(0, ItemQuantity(premium, 431));
                Assert.Equal(0, (int)Loyalty(await Send(client, session, first))["count"]!);
            }
        }
        finally { RemoveDirectory(directory); }

        JsonNode Loyalty(JsonObject response) => response["desc"]!["pAd"]!.AsArray()
            .Single(row => (int?)row?["id"] == loyaltyId)!;
    }

    private static async Task<JsonObject> OpenSubscription(HttpClient client, GameSession session, string key)
    {
        var mail = await Send(client, session, "GetMailList?");
        var pending = Assert.Single(mail["desc"]!["mailList"]!.AsArray(), row => (int?)row?["mNo"] == 50401)!;
        return await Send(client, session, $"AcquireMailItem?mailNo={pending["no"]}&chosenType=2&cKey={key}");
    }

    private static JsonNode Term(JsonObject response) =>
        response["desc"]!["termServiceList"]!.AsArray().Single(row => (int?)row?["abilityID"] == 11089)!;

    private static int RelayStep(JsonObject response, int group) =>
        (int)response["desc"]!["rgl"]!.AsArray().Single(row => (int?)row?["groupID"] == group)!["stepID"]!;
}
