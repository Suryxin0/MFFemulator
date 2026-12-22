using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task AllianceShopUsesEarnedTokensAndRealShopLevelAcrossPricesRewardsAndResets()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        const int energyGoods = 80140001;
        const int weeklyGoods = 80140072;
        const string firstEnergy = "BuyGoods?goodsID=80140001&guID=0&shopVersion=0&cKey=alliance-energy";
        try
        {
            GameSession leader;
            JsonObject energyReceipt;
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                leader = await Open(admin, "Alliance shop lead");
                var peer = await Open(admin, "Alliance shop applicant");
                var gm = server.Services.GetRequiredService<IGameMasterStore>();
                await gm.ExecuteManagementAsync(leader.Binding.AccountId, "alliance-shop-gold-fixture", (account, _) =>
                {
                    account.Balances.Single(row => row.Resource == "gcoin").Amount = 1_000_000;
                    return new GameMasterMutation<bool>(true, "");
                });
                var catalog = server.Services.GetRequiredService<ShopCatalog>();
                var allianceOffers = catalog.Offers.Values.Where(offer => offer.AllianceShopLevel > 0).ToArray();
                Assert.Contains(allianceOffers, offer => offer.Id == energyGoods && offer.DailyLimit == 3);
                Assert.Contains(allianceOffers, offer => offer.Id == weeklyGoods && offer.AllianceShopLevel == 10);
                Assert.Equal(48, catalog.Offers[80140009].Candidates!.Count);
                Assert.Equal(160, catalog.Offers[80140006].Candidates!.Count);
                Assert.NotNull(catalog.Offers[80140003].AllianceExperience);
                Assert.NotNull(catalog.Offers[80140004].AllianceExperience);
                using var catalogueRequest = new MultipartFormDataContent();
                catalogueRequest.Add(new ByteArrayContent(Codec.WriteRequest("GetGoodsList?shopVersion=0", leader.PacketKey,
                    leader.Binding.Token)), "bin");
                using var catalogueResponse = await client.PostAsync("/NM/FF", catalogueRequest);
                catalogueResponse.EnsureSuccessStatusCode();
                var listing = JsonNode.Parse(Codec.ReadResponse(await catalogueResponse.Content.ReadAsByteArrayAsync(),
                    leader.PacketKey, true))!["desc"]!;
                Assert.Equal(allianceOffers.Select(offer => offer.Id).Order(), listing["goodsList"]!.AsArray()
                    .Where(row => (int?)row?["cate"] == 14).Select(row => (int)row!["id"]!).Order());
                Assert.Equal(10, (int)Assert.Single(listing["goodsList"]!.AsArray(), row => (int?)row?["id"] == weeklyGoods)!["rVG"]!);

                var created = await FriendSend(client, leader, $"CreateAlliance?country=cn&guildName={AllianceText("Shop test")}&cKey=shop-create");
                var guild = (long)created["guID"]!;
                await FriendSend(client, peer, $"JoinAlliance?guID={guild}&cKey=shop-apply");
                for (var copy = 0; copy < 4; copy++)
                    await FriendSend(client, leader,
                        $"ContributeAllianceShop?guID={guild}&cQty=50000&isn=0&qty=0&iID=0&ty=0&cKey=shop-donate-{copy}");
                await FriendSend(client, leader, $"ContributeAllianceShop?guID={guild}&cQty=50000&isn=0&qty=0&iID=0&ty=0&cKey=shop-donate-3");
                var achievements = (await FriendSend(client, leader, "GetAchievementList?"))["achievement"]!.AsArray();
                var donated = Assert.Single(achievements, row => (int?)row?["achID"] == 90090)!;
                Assert.Equal(200_000, (int)donated["acc"]!);

                var login = await FriendSend(client, leader, "Login?");
                var originalEnergy = (long)login["ugi"]!["ge"]!;
                Assert.Equal(20, (int)Assert.Single(login["inventory"]!.AsArray(), row => (int?)row?["id"] == 23)!["qty"]!);
                energyReceipt = await FriendSend(client, leader, firstEnergy);
                Assert.Equal(25, (int)energyReceipt["acquiredEnergy"]!);
                Assert.Equal(originalEnergy + 25, (long)energyReceipt["energy"]!);
                Assert.Equal(4, (int)Assert.Single(energyReceipt["updateItemList"]!.AsArray(), row => (int?)row?["id"] == 23)!["qty"]!);
                Assert.Equal(1, PurchaseCount(energyReceipt, "dpc", energyGoods));
                Assert.True(JsonNode.DeepEquals(energyReceipt, await FriendSend(client, leader, firstEnergy)));

                foreach (var player in new[] { leader, peer })
                    await gm.ExecuteManagementAsync(player.Binding.AccountId, "alliance-shop-other-price-fixture", (account, _) =>
                    {
                        var tokens = account.Items.SingleOrDefault(row => row.ItemId == 23);
                        if (tokens is null)
                            account.Items.Add(new AccountItem { InstanceId = 90_023, ItemId = 23, ItemType = 601, Quantity = 4000, DetailsJson = "{}" });
                        else tokens.Quantity = 4000;
                        return new GameMasterMutation<bool>(true, "");
                    });
                await Blocked(peer, firstEnergy.Replace("alliance-energy", "shop-applicant"));
                await Blocked(leader, $"BuyGoods?goodsID={weeklyGoods}&cKey=shop-low-level");

                var contexts = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var db = await contexts.CreateDbContextAsync())
                {
                    var tiers = server.Services.GetRequiredService<AllianceContent>().ShopLevelThresholds;
                    var alliance = await db.Alliances.SingleAsync(row => row.Id == guild);
                    alliance.ShopExperience = tiers[^1];
                    await db.SaveChangesAsync();
                }

                var materials = await FriendSend(client, leader, "BuyGoods?goodsID=80140002&cKey=shop-energy-chip");
                Assert.Equal(25, (int)Assert.Single(materials["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == 2001)!["qty"]!);
                var selectorOffer = catalog.Offers[80140005];
                var pick = selectorOffer.Candidates!.First();
                var selector = await FriendSend(client, leader, $"BuyGoods?goodsID={selectorOffer.Id}&pickItemID={pick.Value}&cKey=shop-selector");
                Assert.Equal(pick.Value, (int)Assert.Single(selector["attachList"]!.AsArray())!["value"]!);
                var deferred = await FriendSend(client, leader, "BuyGoods?goodsID=80140012&cKey=shop-deferred-selector");
                Assert.Equal(1, (int)deferred["isSendMail"]!);
                Assert.True((int)deferred["unreadMailCount"]! > 0);
                foreach (var goods in new[] { 80140006, 80140007, 80140008, 80140009 })
                {
                    var product = catalog.Offers[goods];
                    var box = await FriendSend(client, leader, $"BuyGoods?goodsID={goods}&cKey=shop-box-{goods}");
                    var result = Assert.Single(box["attachList"]!.AsArray())!;
                    Assert.Contains(product.Candidates!, candidate => candidate.Value == (int)result["value"]!);
                    if (goods is 80140006 or 80140009)
                        Assert.InRange(product.Candidates!.Max(row => row.Weight) - product.Candidates!.Min(row => row.Weight), 0, 1);
                    Assert.Equal(1, PurchaseCount(box, "dpc", goods));
                }

                const string heroTermOrder = "BuyGoods?goodsID=80140003&cKey=hero-term-first";
                var termTime = clock.Now.ToUnixTimeSeconds();
                var initialTerm = await FriendSend(client, leader, heroTermOrder);
                Assert.Equal(50010, (int?)initialTerm["newTermService"]?[0]?["newAbilityID"]);
                Assert.Equal(termTime + 86_400, (long?)initialTerm["newTermService"]?[0]?["newAbilityExpireTime"]);
                Assert.True(JsonNode.DeepEquals(initialTerm, await FriendSend(client, leader, heroTermOrder)));
                var shieldTerm = await FriendSend(client, leader, "BuyGoods?goodsID=80140004&cKey=shield-term-first");
                Assert.Equal(50011, (int?)shieldTerm["newTermService"]?[0]?["newAbilityID"]);
                var active = (await admin.LoadGameAccountAsync(leader.Binding))!;
                var isolated = (await admin.LoadGameAccountAsync(peer.Binding))!;
                Assert.Equal(240, AllianceExperienceTerm.AddBattleBonus(active, 120, termTime));
                Assert.Equal(240, AllianceExperienceTerm.AddBattleBonus(active, 120, termTime, shield: true));
                Assert.Equal(120, AllianceExperienceTerm.AddBattleBonus(isolated, 120, termTime));
                Assert.Equal(120, AllianceExperienceTerm.AddBattleBonus(active, 120, termTime + 86_400, shield: true));

                var originalTime = clock.Now;
                clock.Now = DateTimeOffset.FromUnixTimeSeconds(AllianceService.NextDay(termTime) + 1);
                var extension = await FriendSend(client, leader, "BuyGoods?goodsID=80140003&cKey=hero-term-second");
                Assert.Equal(termTime + 172_800, (long?)extension["newTermService"]?[0]?["newAbilityExpireTime"]);
                var late = await FriendSend(client, leader, heroTermOrder);
                Assert.Equal(termTime + 172_800, (long?)late["newTermService"]?[0]?["newAbilityExpireTime"]);
                var termLogin = await FriendSend(client, leader, "Login?");
                Assert.Contains(termLogin["termServiceList"]!.AsArray(),
                    row => (int?)row?["abilityID"] == 50010 && (long?)row?["expireTime"] == termTime + 172_800);
                clock.Now = originalTime;

                var burningBefore = (long)(await FriendSend(client, leader, "Login?"))["ugi"]!["gbp"]!;
                var burning = await FriendSend(client, leader, "BuyGoods?goodsID=80140070&cKey=shop-burning");
                Assert.Equal(burningBefore + 50, (long)burning["ugi"]!["gbp"]!);
                var weekly = await FriendSend(client, leader, $"BuyGoods?goodsID={weeklyGoods}&cKey=shop-weekly");
                Assert.Equal(1, PurchaseCount(weekly, "pll", weeklyGoods));
                await Blocked(leader, $"BuyGoods?goodsID={weeklyGoods}&cKey=shop-weekly-again");
                for (var i = 2; i <= 3; i++)
                {
                    var receipt = await FriendSend(client, leader, $"BuyGoods?goodsID={energyGoods}&cKey=shop-daily-{i}");
                    Assert.Equal(i, PurchaseCount(receipt, "dpc", energyGoods));
                }
                await Blocked(leader, $"BuyGoods?goodsID={energyGoods}&cKey=shop-daily-four");

                clock.Now = clock.Now.AddDays(7);
                var nextWeek = await FriendSend(client, leader, $"BuyGoods?goodsID={weeklyGoods}&cKey=shop-weekly-next");
                Assert.Equal(1, PurchaseCount(nextWeek, "pll", weeklyGoods));
                var nextDay = await FriendSend(client, leader, $"BuyGoods?goodsID={energyGoods}&cKey=shop-daily-next");
                Assert.Equal(1, PurchaseCount(nextDay, "dpc", energyGoods));

                async Task Blocked(GameSession player, string request)
                {
                    using var form = new MultipartFormDataContent();
                    form.Add(new ByteArrayContent(Codec.WriteRequest(request, player.PacketKey, player.Binding.Token)), "bin");
                    using var response = await client.PostAsync("/NM/FF", form);
                    response.EnsureSuccessStatusCode();
                    var result = JsonNode.Parse(Codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), player.PacketKey,
                        false))!;
                    Assert.NotEqual(0, (int)result["err"]!);
                }
            }

            await using var reopened = new WarServer(directory, clock: clock);
            using var resumed = reopened.CreateClient();
            Assert.True(JsonNode.DeepEquals(energyReceipt, await FriendSend(resumed, leader, firstEnergy)));
            Assert.Equal(1, PurchaseCount(await FriendSend(resumed, leader, "Login2?"), "dpc", energyGoods));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static int PurchaseCount(JsonObject result, string field, int goods) =>
            (int)Assert.Single(result[field]!.AsArray(), row => (int?)row?["goodsID"] == goods)!["cnt"]!;
    }
}
