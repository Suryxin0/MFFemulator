using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Server.Protocol;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class ShopWebTests
{
    [Fact]
    public async Task ArtifactOffersDefaultToExactEqualDrawsAndKeepReceiptsThroughOverridesAndRestore()
    {
        const string earlyTicket = "BuyGoods?goodsID=10238&guID=0&cKey=artifact-ticket";
        const string laterTicket = "BuyGoods?goodsID=10238&guID=0&cKey=artifact-second";
        const string normalKey = "shop-artifact:13093";
        const string guaranteedKey = "shop-artifact-guarantee:13093";
        const int artifact = 502000001;
        const int guarantee = 503008901;
        var path = TestDirectory();
        var clock = new ShopClock();
        var now = clock.Now.ToUnixTimeSeconds();
        JsonObject originalReceipt;
        JsonObject newReceipt;
        try
        {
            await using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                var id = await admin.CreateAsync("Artifact shop");
                var session = await admin.OpenSelectedGameSessionAsync();
                var catalog = host.Services.GetRequiredService<ShopCatalog>();
                var artifactTen = catalog.Offers[10238];
                Assert.True(artifactTen.IsOpen(now));
                Assert.False(catalog.Offers[10240].IsOpen(now));
                Assert.Equal(551, artifactTen.Candidates!.Count);
                Assert.All(artifactTen.Candidates!, reward => Assert.Equal(1, reward.Weight));
                Assert.Equal(274, artifactTen.Guaranteed!.Count);
                Assert.All(artifactTen.Guaranteed!, reward => Assert.Equal(1, reward.Weight));
                var displayed = await Send(client, session, "GetGoodsList?", compressed: true);
                Assert.Contains(displayed["desc"]!["goodsList"]!.AsArray(), row => (int?)row?["id"] == 10238);
                await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    account.Balances.Single(balance => balance.Resource == "gcoin").Amount = 200_000;
                    account.Items.Add(new AccountItem
                    {
                        AccountId = id, ItemId = 342, ItemType = 601, InstanceId = 80001901, Quantity = 2, DetailsJson = "{}",
                    });
                    account.Items.Add(new AccountItem
                    {
                        AccountId = id, ItemId = 9501, ItemType = 129, InstanceId = 80001902, Quantity = 250, DetailsJson = "{}",
                    });
                    return new JsonObject();
                });
                originalReceipt = await Send(client, session, earlyTicket);
                Assert.Equal(1, ItemQuantity(originalReceipt, 342));
                Assert.Equal(10, originalReceipt["desc"]!["attachList"]!.AsArray().Count);
                var rewards = host.Services.GetRequiredService<RewardConfiguration>();
                SetOnlyOutcome(rewards, normalKey, artifact);
                SetOnlyOutcome(rewards, guaranteedKey, guarantee);
            }
            await using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                var session = await admin.OpenSelectedGameSessionAsync();
                Assert.True(JsonNode.DeepEquals(originalReceipt, await Send(client, session, earlyTicket)));
                newReceipt = await Send(client, session, laterTicket);
                Assert.Equal(0, ItemQuantity(newReceipt, 342));
                Assert.Equal(1, (int)newReceipt["desc"]!["bonusGoodsYN"]!);
                var pulls = newReceipt["desc"]!["attachList"]!.AsArray();
                Assert.Equal(10, pulls.Count);
                Assert.Equal(9, pulls.Count(row => (int?)row?["value"] == artifact));
                Assert.Single(pulls, row => (int?)row?["value"] == guarantee);
                Assert.All(pulls, row => Assert.Equal(4, (int)row!["cx"]!));
                var free = await Send(client, session, "BuyGoods?goodsID=10214&freePurchase=1&cKey=artifact-free");
                Assert.Equal(now + 86400, FreeDeadline(free, 10214));
                Assert.Single(free["desc"]!["attachList"]!.AsArray());
                var gold = await Send(client, session, "BuyGoods?goodsID=10215&cKey=artifact-gold");
                Assert.Equal(100_000, Amount(gold, "gcoin"));
                Assert.Single(gold["desc"]!["attachList"]!.AsArray());
                var dust = await Send(client, session, "BuyGoods?goodsID=10220&cKey=artifact-dust");
                Assert.Equal(0, ItemQuantity(dust, 9501));
                Assert.Equal(10, dust["desc"]!["attachList"]!.AsArray().Count);
                var account = (await admin.LoadGameAccountAsync(session.Binding))!;
                var instances = account.Items.Where(item => item.ItemType == ArtifactService.ItemType).ToArray();
                Assert.Equal(32, instances.Length);
                Assert.Equal(32, instances.Select(item => item.InstanceId).Distinct().Count());
                var bonus = MailboxService.List(account, now).Where(mail => (int?)mail?["sType"] == 13).ToArray();
                Assert.Equal(2, bonus.Length);
                Assert.All(bonus, mail =>
                {
                    Assert.Equal(151, (int)mail!["aID"]!);
                    Assert.Equal(12, (int)mail["aQty"]!);
                });
                var rewards = host.Services.GetRequiredService<RewardConfiguration>();
                Assert.Null(rewards.Update(normalKey, rewards.Find(normalKey)!.EditVersion, null));
                Assert.Null(rewards.Update(guaranteedKey, rewards.Find(guaranteedKey)!.EditVersion, null));
                newReceipt["desc"]!["fpi"] = free["desc"]!["fpi"]!.DeepClone();
            }
            await using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var session = await host.Services.GetRequiredService<AccountAdministration>().OpenSelectedGameSessionAsync();
                var restored = host.Services.GetRequiredService<ShopCatalog>().Offers[10238];
                Assert.True(restored.IsOpen(now));
                Assert.All(restored.Candidates!, reward => Assert.Equal(1, reward.Weight));
                Assert.All(restored.Guaranteed!, reward => Assert.Equal(1, reward.Weight));
                Assert.True(JsonNode.DeepEquals(newReceipt, await Send(client, session, laterTicket)));
            }
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task PublishedAndReconstructedOddsKeepTheirWeightsAndOnlyMissingPoolsUseExactEqual()
    {
        var path = TestDirectory();
        try
        {
            var clock = new ShopClock { Now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero) };
            await using var host = new Host(path, clock);
            using var client = host.CreateClient();
            var catalog = host.Services.GetRequiredService<ShopCatalog>();
            var rates = host.Services.GetRequiredService<RewardConfiguration>();
            var friendship = catalog.Offers[10003].Candidates!;
            Assert.Equal(266, friendship.Count);
            Assert.All(friendship, reward => Assert.Equal(1, reward.Weight));
            Assert.True(rates.Find("shop:1008")!.Pool.EqualDefault);
            Assert.False(rates.Find("shop:13598")!.Pool.EqualDefault);
            Assert.Equal(1_000_000, catalog.Offers[10231].Candidates!.Sum(reward => reward.Weight));
            var shadowland = catalog.Offers[400001].Candidates!;
            Assert.Equal(211, shadowland.Count);
            Assert.Equal(1_000_000, shadowland.Sum(reward => reward.Weight));
            Assert.Equal(4, shadowland.Count(reward => reward.Type == 3 && reward.Value == 0));

            var admin = host.Services.GetRequiredService<AccountAdministration>();
            await admin.CreateAsync("Standard equal draws");
            var session = await admin.OpenSelectedGameSessionAsync();
            await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                account.Balances.Single(balance => balance.Resource == "gcashFree").Amount = 2_000;
                var fragment = account.Progress.Single(x => x.Name == "accountInfo");
                var profile = JsonNode.Parse(fragment.ValueJson)!.AsObject();
                profile["sLv"] = 50;
                profile["friendshipPoint"] = 3_000;
                fragment.ValueJson = profile.ToJsonString();
                return new JsonObject();
            });
            var reward = await Send(client, session, "BuyGoods?goodsID=10003&cKey=equal-friendship");
            Assert.Single(reward["desc"]!["attachList"]!.AsArray());
            var daily = await Send(client, session, "BuyGoods?goodsID=10127&freePurchase=1&cKey=equal-daily");
            Assert.Equal(clock.Now.ToUnixTimeSeconds() + 86400, FreeDeadline(daily, 10127));
            var card = await Send(client, session, "BuyGoods?goodsID=10055&cKey=equal-card");
            Assert.Equal(10, card["desc"]!["attachList"]!.AsArray().Count);
            Assert.All(card["desc"]!["attachList"]!.AsArray(), row => Assert.Equal(3, (int)row!["cx"]!));
            var guaranteed = catalog.Offers[10055].Guaranteed!;
            Assert.Contains(guaranteed, row => row.Value == (int)card["desc"]!["attachList"]![9]!["value"]!);
            Assert.All(guaranteed, row => Assert.Equal(1, row.Weight));
        }
        finally { RemoveDirectory(path); }
    }

    private static void SetOnlyOutcome(RewardConfiguration rewards, string key, int item)
    {
        var view = rewards.Find(key)!;
        Assert.True(view.Pool.EqualDefault);
        Assert.Contains(view.Pool.Default, row => row.Value == item);
        var weights = view.Pool.Default.Select(row => row.Value == item ? RewardConfiguration.Million : 0).ToArray();
        Assert.Null(rewards.Update(key, view.EditVersion, weights));
    }
}
