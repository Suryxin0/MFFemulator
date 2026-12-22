using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Shadowland;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Catalog;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MFFemulator.Tests;

public sealed partial class ShopWebTests
{
    private const int AgentMarks = 30030;
    private const int WeeklyOffer = 60244;
    private const int GoldOffer = 20002;
    private const int EnergyOffer = 20101;
    private const int RandomOffer = 60203;
    private const int SelectorOffer = 60243;
    private const string AgentPurchase = "BuyGoods?goodsID=30030&purchseQty=2&cKey=agent&guID=0";
    private static readonly DateTimeOffset BeforeReset = new(2026, 12, 17, 14, 59, 59, TimeSpan.Zero);

    [Fact]
    public async Task CacheRevisionChangesOnlyWithDisplayedContent()
    {
        var path = TestDirectory();
        try
        {
            await using var host = new Host(path, new ShopClock());
            using var client = host.CreateClient();
            var services = host.Services;
            var catalog = services.GetRequiredService<ShopCatalog>();
            var admin = services.GetRequiredService<AccountAdministration>();
            await admin.CreateAsync("Catalog");
            var session = await admin.OpenSelectedGameSessionAsync();
            var cold = await Send(client, session, "GetGoodsList?", compressed: true);
            var rows = cold["desc"]!["goodsList"]!.AsArray();
            Assert.Contains(rows, x => (int?)x?["id"] == AgentMarks);
            Assert.Contains(rows, x => (int?)x?["id"] == WeeklyOffer);
            Assert.DoesNotContain(rows, x => (int?)x?["pT"] == 6);
            var pointGoods = Assert.Single(rows, x => (int?)x?["id"] == 241076)!;
            Assert.Equal(100, (int)pointGoods["pT"]!);
            Assert.Equal(365, (int)pointGoods["pID"]!);
            Assert.Equal(99, (int)pointGoods["price"]!);
            Assert.Contains(rows, x => (int?)x?["id"] == 62605 && (int?)x?["gT"] == 103);
            Assert.Contains(cold["desc"]!["shopMenu"]!.AsArray(), x => (int?)x?["smca"] == 30);
            foreach (var tokenMenu in new[] { 11100, 12000, 12300, 12400, 12600, 12700 })
                Assert.Contains(cold["desc"]!["shopMenu"]!.AsArray(), x => (int?)x?["smid"] == tokenMenu);
            Assert.Contains(rows, x => (int?)x?["id"] == 10231);
            Assert.Contains(cold["desc"]!["emblemToDataGoodsID"]!.AsArray(), x => (int?)x == 10231);
            Assert.Contains(cold["desc"]!["shopMenu"]!.AsArray(), x => (int?)x?["smca"] == 1);
            Assert.Contains(cold["desc"]!["bundle"]!.AsArray(), x => (int?)x?["bID"] == 105 && (int?)x?["gID1"] == 10232);
            var cached = (await Send(client, session, $"GetGoodsList?shopVersion={catalog.Version}", compressed: true))["desc"]!;
            Assert.Null(cached["goodsList"]);
            Assert.Null(cached["shopMenu"]);
            Assert.Null(cached["bundle"]);
            Assert.Empty((await Send(client, session, "GetRotationGoodsList?"))["desc"]!["rotationGoodsList"]!.AsArray());

            using var original = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "shop-content.json.gz"));
            using var decompressed = new GZipStream(original, CompressionMode.Decompress);
            var artifact = JsonNode.Parse(decompressed)!.AsObject();
            var changedFile = Path.Combine(path, "shop-content.json.gz");
            ShopCatalog ReadChanged()
            {
                using (var file = File.Create(changedFile))
                using (var zipped = new GZipStream(file, CompressionMode.Compress))
                using (var writer = new StreamWriter(zipped))
                    writer.Write(artifact.ToJsonString());
                return ShopCatalog.Load(changedFile, Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "shop-emblem-weights.json"),
                    services.GetRequiredService<UniformShopContent>(), services.GetRequiredService<ItemIndexContent>(),
                    services.GetRequiredService<RewardInventory>(), services.GetRequiredService<EmblemContent>(),
                    services.GetRequiredService<ShopRedemptionContent>(),
                    services.GetRequiredService<NativeHeroShop>(),
                    services.GetRequiredService<MFFemulator.Game.CinematicBattle.CinematicBattleContent>(),
                    allianceDrawsPath: Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "alliance-shop-draws.json"),
                    mailbox: services.GetRequiredService<MailboxService>(), jarvis: services.GetRequiredService<JarvisContent>(),
                    packages: services.GetRequiredService<ItemPackageContent>(),
                    eventQuestShopPath: Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "event-quest-shop.json"));
            }
            var originalRow = artifact["goods"]![AgentMarks.ToString()]!.AsObject();
            artifact["goods"]![AgentMarks.ToString()] = new JsonObject(originalRow.Reverse()
                .Select(x => KeyValuePair.Create(x.Key, x.Value?.DeepClone())));
            Assert.Equal(catalog.Version, ReadChanged().Version);
            artifact["goods"]![AgentMarks.ToString()]!["price"] = 151;
            var revised = ReadChanged();
            Assert.NotEqual(catalog.Version, revised.Version);
            var updated = revised.Catalogue(catalog.Version)["goodsList"]!.AsArray()
                .Single(x => (int?)x?["id"] == AgentMarks)!;
            Assert.Equal(151, (int)updated["price"]!);
            Assert.Null(revised.Catalogue(revised.Version)["goodsList"]);
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task CurrencyAndItemPurchasesPersistAcrossResetRetryRestartAndAccounts()
    {
        var path = TestDirectory();
        var clock = new ShopClock();
        GameSession session;
        JsonObject first;
        try
        {
            await using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                await admin.CreateAsync("Shop A");
                session = await admin.OpenSelectedGameSessionAsync();
                await Seed(admin, session, host.Services.GetRequiredService<ItemIndexContent>());
                var simultaneous = await Task.WhenAll(Send(client, session, AgentPurchase), Send(client, session, AgentPurchase));
                first = simultaneous[0];
                Assert.True(JsonNode.DeepEquals(first, simultaneous[1]));
                Assert.Equal(25_000 - 300, Amount(first, "gcashFree"));
                Assert.Equal(400, ItemQuantity(first, 1210001));
                Assert.Equal(2, Count(first, "dpc", AgentMarks));
                Assert.Equal(1, (int)first["desc"]![UniformService.FirstPurchaseField]!);

                var gold = await Send(client, session, $"BuyGoods?goodsID={GoldOffer}&purchseQty=2&cKey=gold");
                Assert.Equal(120_000, Amount(gold, "gcoin"));
                Assert.Equal(25_000 - 400, Amount(gold, "gcashFree"));
                var energy = await Send(client, session, $"BuyGoods?goodsID={EnergyOffer}&fpPurchseQty=2&cKey=energy");
                Assert.Equal(2000, (int)energy["desc"]!["friendshipPoint"]!);
                Assert.Equal(390, Amount(energy, "ge"));
                Assert.True(JsonNode.DeepEquals(first, await Send(client, session, AgentPurchase)));

                var weekly = await Send(client, session, $"BuyGoods?goodsID={WeeklyOffer}&purchseQty=3&cKey=week");
                Assert.Equal(300, ItemQuantity(weekly, 1140001));
                Assert.Equal(3, Count(weekly, "pll", WeeklyOffer));
                Assert.Equal(0, (int)weekly["desc"]!["updateItemList"]!.AsArray()
                    .Single(x => (long?)x?["isn"] == 80000001)!["qty"]!);
                Assert.Equal(BeforeReset.AddSeconds(1).ToUnixTimeSeconds(), (long)weekly["desc"]!["plnat"]![0]!["naTime"]!);
                var login = await Send(client, session, "Login2?", compressed: true);
                Assert.Equal(2, Count(login, "dpc", AgentMarks));
                Assert.Equal(3, Count(login, "pll", WeeklyOffer));
                Assert.Equal(1, (int)(await Send(client, session, $"BuyGoods?goodsID={WeeklyOffer}&cKey=week-over",
                    expectedError: 1))["err"]!);

                clock.Now = BeforeReset.AddSeconds(1);
                var refreshed = await Send(client, session, $"GetGoodsList?shopVersion={host.Services.GetRequiredService<ShopCatalog>().Version}",
                    compressed: true);
                Assert.Null(refreshed["desc"]!["goodsList"]);
                Assert.Empty(refreshed["desc"]!["dpc"]!.AsArray());
                Assert.Empty(refreshed["desc"]!["pll"]!.AsArray());
                var afterReset = await Send(client, session, $"BuyGoods?goodsID={WeeklyOffer}&cKey=next-week");
                Assert.Equal(400, ItemQuantity(afterReset, 1140001));
                Assert.Equal(1, Count(afterReset, "pll", WeeklyOffer));

                var otherId = await admin.CreateAsync("Shop B");
                await admin.SelectAsync(otherId);
                var other = await admin.OpenSelectedGameSessionAsync();
                await Seed(admin, other, host.Services.GetRequiredService<ItemIndexContent>());
                var independent = await Send(client, other, AgentPurchase);
                Assert.Equal(25_000 - 300, Amount(independent, "gcashFree"));
                Assert.Equal(400, ItemQuantity(independent, 1210001));
                Assert.Empty(independent["desc"]!["pll"]!.AsArray());
            }
            await using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                await admin.SelectAsync(session.Binding.AccountId);
                var relogin = await admin.OpenSelectedGameSessionAsync();
                Assert.True(JsonNode.DeepEquals(first, await Send(client, relogin, AgentPurchase)));
                var login = await Send(client, relogin, "Login2?", compressed: true);
                Assert.Equal(1, Count(login, "pll", WeeklyOffer));
                Assert.Empty(login["desc"]!["dpc"]!.AsArray());
                var account = (await admin.LoadGameAccountAsync(relogin.Binding))!;
                Assert.Equal(120_000, account.Balances.Single(x => x.Resource == "gcoin").Amount);
                Assert.Equal(400, account.Items.Single(x => x.ItemId == 1140001).Quantity);
            }
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task WeightedDrawAndSelectorUseTheSameAtomicInventoryTransaction()
    {
        var path = TestDirectory();
        try
        {
            await using var host = new Host(path, new ShopClock());
            using var client = host.CreateClient();
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            var catalog = host.Services.GetRequiredService<ShopCatalog>();
            await admin.CreateAsync("Draw and select");
            var session = await admin.OpenSelectedGameSessionAsync();
            await Seed(admin, session, host.Services.GetRequiredService<ItemIndexContent>());
            var actual = catalog.Offers[RandomOffer].Candidates!.First(x => x.Weight > 0);
            var draw = await Send(client, session, $"BuyGoods?goodsID={RandomOffer}&cKey=random");
            var outcomes = draw["desc"]!["attachList"]!.AsArray();
            Assert.Equal(10, outcomes.Count);
            Assert.All(outcomes, x => Assert.Equal(actual.Value, (int)x!["value"]!));
            Assert.Equal(10L * actual.Quantity, draw["desc"]!["updateItemList"]!.AsArray()
                .Where(x => (int?)x?["id"] == actual.Value).Sum(x => (long)x!["qty"]!));

            var target = catalog.Offers[SelectorOffer].Candidates!.Last();
            var selected = $"BuyGoods?goodsID={SelectorOffer}&pickItemID={target.Value}&cKey=selector";
            var before = (await admin.LoadGameAccountAsync(session.Binding))!;
            var factory = host.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER abort_shop BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture failure'); END");
            await Send(client, session, selected, status: HttpStatusCode.BadRequest);
            var after = (await admin.LoadGameAccountAsync(session.Binding))!;
            Assert.Equal(before.Items.Where(x => x.ItemId == 116).Sum(x => x.Quantity),
                after.Items.Where(x => x.ItemId == 116).Sum(x => x.Quantity));
            Assert.DoesNotContain(after.Items, x => x.ItemId == target.Value && !before.Items.Any(y => y.InstanceId == x.InstanceId));
            Assert.Equal(before.Progress.Single(x => x.Name == "shopPurchases").ValueJson,
                after.Progress.Single(x => x.Name == "shopPurchases").ValueJson);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER abort_shop");
            var selectedReply = await Send(client, session, selected);
            Assert.Equal(target.Value, (int)selectedReply["desc"]!["attachList"]![0]!["value"]!);
            Assert.True(JsonNode.DeepEquals(selectedReply, await Send(client, session, selected)));
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task EmblemSupplyUsesTheReconstructedRatesAndGrantsOrConvertsWithTheCapturedShape()
    {
        var path = TestDirectory();
        try
        {
            await using var host = new Host(path, new ShopClock());
            using var client = host.CreateClient();
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            var catalog = host.Services.GetRequiredService<ShopCatalog>();
            var emblems = host.Services.GetRequiredService<EmblemContent>();
            await admin.CreateAsync("Emblem supply");
            var session = await admin.OpenSelectedGameSessionAsync();
            await Seed(admin, session, host.Services.GetRequiredService<ItemIndexContent>());
            var candidates = catalog.Offers[10231].Candidates!;
            Assert.Equal(82, candidates.Count);
            Assert.Equal(new[] { 588001, 300000, 60000, 30000, 17000, 4999 }, candidates
                .GroupBy(x => emblems.Emblems[x.Value].Rarity).OrderBy(x => x.Key).Select(x => x.Sum(y => y.Weight)).ToArray());
            Assert.Equal(21001, candidates.Single(x => x.Value == 32000001).Weight);
            Assert.Equal(834, candidates.Single(x => x.Value == 32000002).Weight);
            var expected = emblems.Emblems[candidates[0].Value];
            var first = await Send(client, session, "BuyGoods?goodsID=10231&cKey=first&guID=0");
            Assert.Equal(24_925, Amount(first, "gcashFree"));
            Assert.Equal(expected.EmblemId, (int)first["desc"]!["attachEmblemList"]![0]!["emblemID"]!);
            Assert.Equal(1, (int)first["desc"]!["attachEmblemList"]![0]!["level"]!);
            Assert.Equal(5, (int)first["desc"]!["attachList"]![0]!["cx"]!);
            Assert.Empty(first["desc"]!["convertEmblemList"]!.AsArray());
            const string repeat = "BuyGoods?goodsID=10231&cKey=second&guID=0";
            var duplicate = await Send(client, session, repeat);
            Assert.Equal(24_850, Amount(duplicate, "gcashFree"));
            Assert.Empty(duplicate["desc"]!["attachEmblemList"]!.AsArray());
            Assert.Equal(expected.EmblemId, (int)duplicate["desc"]!["convertEmblemList"]![0]!["originalEmblem"]!);
            Assert.Equal(expected.EmblemToMapQty, ItemQuantity(duplicate, expected.MapId));
            Assert.True(JsonNode.DeepEquals(duplicate, await Send(client, session, repeat)));
            var login = await Send(client, session, "Login?", compressed: true);
            Assert.Equal(expected.EmblemId, (int)Assert.Single(login["desc"]![EmblemService.StateField]!["emblemList"]!.AsArray())!["emblemID"]!);

            var rules = host.Services.GetRequiredService<ItemIndexContent>();
            var token = rules.Items.Single(x => x.ItemId == 347);
            await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                InventoryChanges.Add(account, token.ItemId, token.ItemType, token.MaxStack, 1);
                return new JsonObject();
            });
            var bundle = await Send(client, session, "BuyGoods?goodsID=10232&cKey=crystal-bundle");
            Assert.Equal(24_850 - catalog.Offers[10232].Quote(BeforeReset.ToUnixTimeSeconds(), 0), Amount(bundle, "gcashFree"));
            AssertRareSlot(bundle, emblems);
            var ticket = await Send(client, session, "BuyGoods?goodsID=10241&cKey=ticket-bundle");
            Assert.Equal(Amount(bundle, "gcashFree"), Amount(ticket, "gcashFree"));
            Assert.Equal(0, ItemQuantity(ticket, 347));
            AssertRareSlot(ticket, emblems);
        }
        finally { RemoveDirectory(path); }
    }

    private static void AssertRareSlot(JsonObject reply, EmblemContent emblems)
    {
        var outcomes = reply["desc"]!["attachList"]!.AsArray();
        Assert.Equal(10, outcomes.Count);
        Assert.Equal(3, emblems.Emblems[(int)outcomes[^1]!["value"]!].Rarity);
        Assert.Null(reply["desc"]!["pAd"]);
    }

    [Fact]
    public async Task LocalShadowlandOfferChargesOnceAndEnablesTheTimedGameBenefit()
    {
        var path = TestDirectory();
        var clock = new ShopClock();
        try
        {
            await using var host = new Host(path, clock);
            using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            var selected = await admin.CreateAsync("Shadowland purchaser");
            var other = await admin.CreateAsync("Shadowland other account");
            await admin.ExecuteManagementAsync(selected, "fixture", (account, _) =>
            {
                account.Balances.Single(row => row.Resource == "gcashFree").Amount = 50;
                account.Balances.Single(row => row.Resource == "gcashPay").Amount = 550;
                return new GameMasterMutation<bool>(true, "");
            });
            await admin.SelectAsync(selected);
            var session = await admin.OpenSelectedGameSessionAsync();
            var page = await client.GetStringAsync("/Shop");
            var label = WebUtility.HtmlDecode(page);
            Assert.Contains("神盾局的援助", label);
            Assert.Contains("支付 300 水晶", label);
            Assert.Contains("购买 21 天", label);
            var requestId = Field(page, "requestId");

            await admin.SelectAsync(other);
            await Buy(page, requestId, session.Binding.Generation);
            Assert.Equal(550, (await admin.ReadGameMasterStateAsync(selected))!.Balances["gcashPay"]);
            await admin.SelectAsync(selected);
            await Buy(page, requestId, session.Binding.Generation + 1);
            Assert.Equal(550, (await admin.ReadGameMasterStateAsync(selected))!.Balances["gcashPay"]);

            await Buy(page, requestId, session.Binding.Generation);
            await Buy(page, requestId, session.Binding.Generation);
            var first = await Send(client, session, "Login?", compressed: true);
            Assert.Equal(0, Amount(first, "gcashFree"));
            Assert.Equal(300, Amount(first, "gcashPay"));
            var expiry = clock.Now.AddDays(21).ToUnixTimeSeconds();
            Assert.Equal(expiry, (long)Term(first)["expireTime"]!);
            Assert.Equal(expiry, (long)Term(await Send(client, session, "AttendanceInfo?"))["expireTime"]!);

            clock.Now = clock.Now.AddMinutes(1);
            page = await client.GetStringAsync("/Shop");
            await Buy(page, Field(page, "requestId"), session.Binding.Generation);
            await Buy(page, Guid.NewGuid().ToString(), session.Binding.Generation);
            var renewed = await Send(client, session, "Login?", compressed: true);
            Assert.Equal(0, Amount(renewed, "gcashPay"));
            Assert.Equal(expiry + 21 * 86_400L, (long)Term(renewed)["expireTime"]!);

            var rules = host.Services.GetRequiredService<ShadowlandContent>();
            var stage = rules.Regular[1].Stages[0];
            var team = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes("3,0,0")));
            Assert.Equal(10, await WinOrdinary("active"));
            clock.Now = DateTimeOffset.FromUnixTimeSeconds(expiry + 21 * 86_400L);
            Assert.Equal(5, await WinOrdinary("expired"));

            async Task Buy(string html, string key, int generation)
            {
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = Field(html, "__RequestVerificationToken"),
                    ["accountId"] = selected.ToString(), ["generation"] = generation.ToString(), ["requestId"] = key,
                });
                using var response = await client.PostAsync("/Shop?handler=BuyShadowland", form);
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            }

            async Task<int> WinOrdinary(string attempt)
            {
                var start = await Send(client, session,
                    $"StartShadowLand?floor=1&step={stage.Step}&stageID={stage.Id}&heroIDList={team}&cKey=sl-offer-{attempt}");
                var result = await Send(client, session, $"FinishShadowLand?floor=1&gameKey={start["desc"]!["gameKey"]}&finishType=1");
                var reward = Assert.Single(result["desc"]!["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == rules.TokenItem);
                return (int)reward!["qty"]!;
            }

            static JsonNode Term(JsonObject reply) => Assert.Single(reply["desc"]!["termServiceList"]!.AsArray(),
                row => (int?)row?["abilityID"] == 11135)!;
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task NativePointPurchasesSettleVipMileageAndFirstPurchaseExactlyOnce()
    {
        var path = TestDirectory();
        var clock = new ShopClock();
        try
        {
            await using var host = new Host(path, clock);
            using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            var firstAccount = await admin.CreateAsync("Local redemption A");
            var secondAccount = await admin.CreateAsync("Local redemption B");
            foreach (var id in new[] { firstAccount, secondAccount })
                await admin.ExecuteManagementAsync(id, "fixture", (account, _) =>
                {
                    account.Balances.Single(x => x.Resource == "gcashFree").Amount = 4000;
                    account.Balances.Single(x => x.Resource == "gcashPay").Amount = 4000;
                    return new GameMasterMutation<bool>(true, "");
                });
            var page = await client.GetStringAsync("/Shop");
            Assert.Contains("Local redemption A", page);
            Assert.DoesNotContain("handler=Redeem", page);
            var csrf = Field(page, "__RequestVerificationToken");
            var request = Field(page, "requestId");

            async Task SetPoints(string requestId, string points)
            {
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = csrf,
                    ["accountId"] = firstAccount.ToString(),
                    ["generation"] = "0",
                    ["requestId"] = requestId,
                    ["amount"] = points,
                });
                using var result = await client.PostAsync("/Shop?handler=SetPoints", form);
                Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
            }
            var gameSession = await admin.OpenSelectedGameSessionAsync();
            Task<JsonObject> Buy(int goods, string key, int error = 0, int count = 1, HttpStatusCode status = HttpStatusCode.OK) =>
                Send(client, gameSession, $"BuyGoods?goodsID={goods}&purchseQty={count}&cKey={key}", expectedError: error, status: status);
            async Task ReceivePackage(int goods, int package, string key)
            {
                var mailRows = (await Send(client, gameSession, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
                var pending = Assert.Single(mailRows, x => (int?)x?["sType"] == 30 && (int?)x?["mNo"] == goods)!;
                Assert.Equal(103, (int)pending["aType"]!);
                Assert.Equal(package, (int)pending["aID"]!);
                var previous = mailRows.Select(x => (long)x!["no"]!).ToHashSet();
                var requestText = $"AcquireMailItem?mailNo={pending["no"]}&chosenType=2&cKey={key}";
                var reply = await Send(client, gameSession, requestText);
                Assert.Equal((long)pending["no"]!, (long)reply["desc"]!["no"]!);
                Assert.Equal(package, (int)reply["desc"]!["packageID"]!);
                Assert.NotEmpty(reply["desc"]!["newMailList"]!.AsArray());
                Assert.True(JsonNode.DeepEquals(reply, await Send(client, gameSession, requestText)));
                var after = (await Send(client, gameSession, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
                Assert.DoesNotContain(after, x => (long?)x?["no"] == (long)pending["no"]!);
                var gifts = after.Where(x => !previous.Contains((long)x!["no"]!)).ToArray();
                Assert.NotEmpty(gifts);
                foreach (var gift in gifts)
                    await Send(client, gameSession, $"AcquireMailItem?mailNo={gift!["no"]}&chosenType=2&cKey={key}-gift-{gift["no"]}");
            }

            await admin.SelectAsync(secondAccount);
            await SetPoints(request, "10.25");
            var other = await admin.OpenSelectedGameSessionAsync();
            await Send(client, other, "BuyGoods?goodsID=241076&cKey=point-other", expectedError: 1);
            Assert.False((await admin.ReadGameMasterStateAsync(firstAccount))!.Balances.ContainsKey(ShopPoints.Resource));
            Assert.False((await admin.ReadGameMasterStateAsync(secondAccount))!.Balances.ContainsKey(ShopPoints.Resource));
            await admin.SelectAsync(firstAccount);
            await Send(client, gameSession, "GetFirstPurchaseReward?", expectedError: 1);
            var seed = (await admin.ReadGameMasterStateAsync(firstAccount))!.Items.Where(x => x.ItemId == 1070001).Sum(x => x.Quantity);
            await Buy(241076, request, error: 1);
            Assert.Equal(seed, (await admin.ReadGameMasterStateAsync(firstAccount))!.Items.Where(x => x.ItemId == 1070001).Sum(x => x.Quantity));
            await SetPoints(request, "10.25");
            var pointInventory = (await Send(client, gameSession, "Login?", compressed: true))["desc"]!["inventory"]!.AsArray();
            Assert.Equal(1025, (int)Assert.Single(pointInventory, x => (int?)x?["id"] == 365)!["qty"]!);
            await Buy(241076, "over-daily", error: 1, count: 2);
            var first = await Buy(241076, request);
            Assert.Equal(926, ItemQuantity(first, 365));
            Assert.Equal(0, (int)first["desc"]!["isSendMail"]!);
            Assert.Equal(seed + 750, ItemQuantity(first, 1070001));
            Assert.DoesNotContain((await Send(client, gameSession, "GetMailList?"))["desc"]!["mailList"]!.AsArray(),
                x => (int?)x?["mNo"] == 241076);
            Assert.Equal(1, Count(first, "dpc", 241076));
            Assert.Equal(1, (int)first["desc"]!["mC"]!);
            Assert.Equal(0, (int)first["desc"]!["firstPurchaseInfo"]!["rewardCount"]!);
            await Buy(241076, "same-day-second", error: 1);
            clock.Now = clock.Now.AddSeconds(1);
            Assert.True(JsonNode.DeepEquals(first, await Buy(241076, request)));
            await SetPoints(request, "10.25");
            var unchanged = (await admin.ReadGameMasterStateAsync(firstAccount))!;
            Assert.Equal(926, unchanged.Balances[ShopPoints.Resource]);
            Assert.Equal(4000, unchanged.Balances["gcashFree"]);
            Assert.Equal(seed + 750, unchanged.Items.Where(x => x.ItemId == 1070001).Sum(x => x.Quantity));
            await Buy(241076, "next-day");
            var tomorrow = (await admin.ReadGameMasterStateAsync(firstAccount))!;
            Assert.Equal(827, tomorrow.Balances[ShopPoints.Resource]);
            Assert.Equal(4000, tomorrow.Balances["gcashPay"]);
            Assert.Equal(seed + 1500, tomorrow.Items.Where(x => x.ItemId == 1070001).Sum(x => x.Quantity));
            var bundleRequest = Guid.NewGuid().ToString();
            var factory = host.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER abort_points BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture failure'); END");
            await Buy(62605, bundleRequest, status: HttpStatusCode.BadRequest);
            var rollback = (await admin.ReadGameMasterStateAsync(firstAccount))!;
            Assert.Equal(827, rollback.Balances[ShopPoints.Resource]);
            Assert.Equal(4000, rollback.Balances["gcashPay"]);
            Assert.Equal(seed + 1500, rollback.Items.Where(x => x.ItemId == 1070001).Sum(x => x.Quantity));
            var rolledBackLogin = await Send(client, gameSession, "Login2?", compressed: true);
            Assert.Equal(2, (int)rolledBackLogin["desc"]!["mC"]!);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER abort_points");
            var bundleReply = await Buy(62605, bundleRequest);
            Assert.Equal(1, Count(bundleReply, "pll", 62605));
            Assert.Equal(328, ItemQuantity(bundleReply, 365));
            Assert.Equal(0, (int)bundleReply["desc"]!["isSendMail"]!);
            Assert.Empty(bundleReply["desc"]!["attachedItemList"]!.AsArray());
            Assert.Equal(seed + 1500, (await admin.ReadGameMasterStateAsync(firstAccount))!.Items.Where(x => x.ItemId == 1070001).Sum(x => x.Quantity));
            await ReceivePackage(62605, 17116, "growth-pack");
            var bundle = (await admin.ReadGameMasterStateAsync(firstAccount))!;
            Assert.Equal(328, bundle.Balances[ShopPoints.Resource]);
            Assert.Equal(4550, bundle.Balances["gcashPay"]);
            Assert.Equal(seed + 2500, bundle.Items.Where(x => x.ItemId == 1070001).Sum(x => x.Quantity));
            var crystalRequest = Guid.NewGuid().ToString();
            var oneCrystalPurchase = await Buy(50992, crystalRequest);
            Assert.True(JsonNode.DeepEquals(oneCrystalPurchase, await Buy(50992, crystalRequest)));
            Assert.Equal(330, (int)oneCrystalPurchase["desc"]!["vip"]!["current"]!);
            Assert.Equal(0, (int)oneCrystalPurchase["desc"]!["isSendMail"]!);
            Assert.Equal(4355, Amount(oneCrystalPurchase, "gcashFree"));
            var login = await Send(client, gameSession, "Login?", compressed: true);
            Assert.Null(login["desc"]!["ugi"]![ShopPoints.Resource]);
            Assert.Equal(4355, (int)login["desc"]!["ugi"]!["gcashFree"]!);
            Assert.Equal(330, (int)login["desc"]!["vip"]!["current"]!);
            Assert.Equal(1, (int)login["desc"]!["vip"]!["level"]!);
            Assert.Equal(800, (int)login["desc"]!["vip"]!["next"]!);
            var mileageLogin = await Send(client, gameSession, "Login2?", compressed: true);
            Assert.Equal(10, (int)mileageLogin["desc"]!["mC"]!);
            var resetAt = new DateTimeOffset(2026, 12, 31, 15, 0, 0, TimeSpan.Zero);
            var resetTimestamp = resetAt.ToUnixTimeSeconds();
            Assert.Equal(resetTimestamp, (long)mileageLogin["desc"]!["nmRT"]!);
            await SetPoints(Guid.NewGuid().ToString(), "30.00");
            var crossing = Guid.NewGuid().ToString();
            var crossings = await Task.WhenAll(Buy(50995, crossing), Buy(50995, crossing));
            Assert.True(JsonNode.DeepEquals(crossings[0], crossings[1]));
            Assert.Equal(40, (int)crossings[0]["desc"]!["mC"]!);
            Assert.Equal(1, ItemQuantity(crossings[0], 365));
            var beforeClaim = (await admin.ReadGameMasterStateAsync(firstAccount))!.Balances["gcashFree"];
            Assert.Equal(8055, beforeClaim);
            var mail = (await Send(client, gameSession, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            var rewards = mail.Where(x => (int?)x?["sType"] == 18).ToArray();
            Assert.Equal(3, rewards.Length);
            Assert.DoesNotContain(mail, x => (int?)x?["aID"] == 2384);
            var box = rewards.Single(x => (int?)x?["aID"] == 1988)!;
            Assert.Equal(300, (int)box["aType"]!);
            var crystals = rewards.Single(x => (int?)x?["aType"] == 4)!;
            Assert.Equal(300, (int)crystals["aQty"]!);
            var selector = rewards.Single(x => (int?)x?["aID"] == 2385)!;
            Assert.Equal(307, (int)selector["aType"]!);
            var claimed = await Send(client, gameSession, $"AcquireMailItem?mailNo={crystals["no"]}&chosenType=0&cKey=mileage-mail");
            Assert.Equal(beforeClaim + 300, Amount(claimed, "gcashFree"));
            var account = (await admin.LoadGameAccountAsync(gameSession.Binding))!;
            Assert.True(PaidShopProgress.HasFirstPurchase(account));
            Assert.False(PaidShopProgress.HasClaimedFirstPurchase(account));
            var claimRequest = await Send(client, gameSession, "GetFirstPurchaseReward?");
            Assert.Equal(2384, (int)claimRequest["desc"]!["rewardItem"]!["value"]!);
            Assert.Equal(1, (int)claimRequest["desc"]!["firstPurchaseInfo"]!["rewardCount"]!);
            Assert.True(JsonNode.DeepEquals(claimRequest, await Send(client, gameSession, "GetFirstPurchaseReward?")));
            var withFirstPurchase = (await Send(client, gameSession, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            var firstPurchase = Assert.Single(withFirstPurchase, x => (int?)x?["aID"] == 2384)!;
            Assert.Equal(307, (int)firstPurchase["aType"]!);
            clock.Now = resetAt.AddSeconds(-1);
            Assert.Equal(40, (int)(await Send(client, gameSession, "GetGoodsList?", compressed: true))["desc"]!["mC"]!);
            clock.Now = resetAt;
            Assert.Equal(beforeClaim + 300, (await admin.ReadGameMasterStateAsync(firstAccount))!.Balances["gcashFree"]);
            Assert.Equal(0, (int)(await Send(client, gameSession, "GetGoodsList?", compressed: true))["desc"]!["mC"]!);
            Assert.Equal(3630, (int)(await Send(client, gameSession, "Login?", compressed: true))["desc"]!["vip"]!["current"]!);
            var selectorClaim = await Send(client, gameSession,
                $"AcquireMailItem?mailNo={selector["no"]}&pickItemID=1000226&chosenType=0&cKey=mileage-selector");
            Assert.Equal(1000226, (int)selectorClaim["desc"]!["attachList"]![0]!["value"]!);

            var boxRequest = $"AcquireMailItem?mailNo={box["no"]}&chosenType=0&cKey=mileage-six-star";
            var beforeDraw = (await admin.LoadGameAccountAsync(gameSession.Binding))!;
            var heroClaim = await Send(client, gameSession, boxRequest);
            Assert.Null(heroClaim["desc"]!["sendMailItem"]);
            var resultList = (await Send(client, gameSession, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            Assert.DoesNotContain(resultList, x => (int?)x?["sType"] == 35 || (int?)x?["aID"] == 1988);
            if (heroClaim["desc"]!["newHeroList"] is JsonArray heroes)
            {
                var newHero = heroes[0]!;
                var beforeHero = beforeDraw.Characters.SingleOrDefault(x =>
                    (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == (int)newHero["gid"]!);
                Assert.Equal(beforeHero?.Level ?? 1, (int)newHero["lv"]!);
                Assert.Equal(60, (int)newHero["mLv"]!);
                Assert.Equal(6, (int)newHero["grade"]!);
            }
            else Assert.Equal(256, (int)heroClaim["desc"]!["attachList"]![0]!["qty"]!);
            Assert.True(JsonNode.DeepEquals(heroClaim, await Send(client, gameSession, boxRequest)));

            var oldHero = (await admin.LoadGameAccountAsync(gameSession.Binding))!.Characters
                .Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1);
            var oldDetails = JsonNode.Parse(oldHero.DetailsJson)!;
            var firstReward = $"AcquireMailItem?mailNo={firstPurchase["no"]}&pickItemID=1000136&chosenType=0&cKey=first-purchase-tier3";
            var upgrade = await Send(client, gameSession, firstReward);
            Assert.True(JsonNode.DeepEquals(upgrade, await Send(client, gameSession, firstReward)));
            var tier3 = upgrade["desc"]!["newHeroList"]![0]!;
            Assert.Equal(36, (int)tier3["id"]! % 100);
            Assert.Equal(70, (int)tier3["lv"]!);
            Assert.Equal(70, (int)tier3["mLv"]!);
            Assert.Equal(6, (int)tier3["aLv"]!);
            Assert.Equal(7, (int)tier3["pg"]!);
            Assert.Equal(0, (int)tier3["psp"]!);
            Assert.Equal(0, (int)tier3["rpup"]!);
            Assert.All(tier3["equipments"]!.AsArray().Take(4), x => Assert.Equal(25, (int)x!["id"]! % 100));
            foreach (var (earlier, upgraded) in oldDetails["equipments"]!.AsArray().Zip(tier3["equipments"]!.AsArray()))
                foreach (var segment in ((string?)earlier?["opt"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                    Assert.Contains(segment, ((string)upgraded!["opt"]!).Split(','));
            Assert.Equal(oldDetails["skill"]!.AsArray().Select(x => (int)x! % 100),
                tier3["skill"]!.AsArray().Take(oldDetails["skill"]!.AsArray().Count).Select(x => (int)x! % 100));
            Assert.True(JsonNode.DeepEquals(claimRequest, await Send(client, gameSession, "GetFirstPurchaseReward?")));
            Assert.DoesNotContain((await Send(client, gameSession, "GetMailList?"))["desc"]!["mailList"]!.AsArray(),
                x => (int?)x?["aID"] == 2384);
            Assert.Contains((await Send(client, gameSession, "Login?", compressed: true))["desc"]!["heroList"]!.AsArray(),
                x => (int?)x?["id"] == (int)tier3["id"]! && (int?)x?["lv"] == 70);

            await admin.ResetAsync(firstAccount);
            await Buy(241076, request, status: HttpStatusCode.Unauthorized);
            var reset = (await admin.ReadGameMasterStateAsync(firstAccount))!;
            Assert.Equal(1, reset.Generation);
            Assert.False(reset.Balances.ContainsKey(ShopPoints.Resource));
            Assert.Equal(seed, reset.Items.Where(x => x.ItemId == 1070001).Sum(x => x.Quantity));
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task PointBatchAndFirstPurchaseRemainIsolatedAfterRestart()
    {
        var path = TestDirectory();
        var clock = new ShopClock();
        const string purchase = "BuyGoods?goodsID=50992&purchseQty=2&cKey=point-batch";
        JsonObject first;
        JsonObject claim;
        try
        {
            await using (var host = new Host(path, clock))
            {
                using var client = host.CreateClient();
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                var id = await admin.CreateAsync("Point batch");
                var session = await admin.OpenSelectedGameSessionAsync();
                await admin.ExecuteManagementAsync(id, "fixture", (account, _) =>
                {
                    ShopPoints.SetBalance(account, 900);
                    return new GameMasterMutation<bool>(true, "");
                });
                first = await Send(client, session, purchase);
                Assert.Equal(302, ItemQuantity(first, 365));
                Assert.Equal(6, (int)first["desc"]!["mC"]!);
                Assert.Equal(660, (int)first["desc"]!["vip"]!["current"]!);
                claim = await Send(client, session, "GetFirstPurchaseReward?");
                Assert.Equal(2384, (int)claim["desc"]!["rewardItem"]!["value"]!);
            }

            await using var restarted = new Host(path, clock);
            using var reopened = restarted.CreateClient();
            var store = restarted.Services.GetRequiredService<AccountAdministration>();
            var freshSession = await store.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(first, await Send(reopened, freshSession, purchase)));
            Assert.True(JsonNode.DeepEquals(claim, await Send(reopened, freshSession, "GetFirstPurchaseReward?")));
            var accountState = (await store.LoadGameAccountAsync(freshSession.Binding))!;
            Assert.Equal(302, ShopPoints.Balance(accountState));
            Assert.DoesNotContain(accountState.Items, x => x.ItemId == 365);
            var mails = (await Send(reopened, freshSession, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            Assert.DoesNotContain(mails, x => (int?)x?["mNo"] == 50992);
            Assert.Equal(710, accountState.Balances.Single(x => x.Resource == "gcashFree").Amount);
            Assert.Single(mails, x => (int?)x?["aID"] == 1988);
            var firstPurchase = Assert.Single(mails, x => (int?)x?["aID"] == 2384)!;
            Assert.DoesNotContain(accountState.Characters, x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 8);
            var freshHero = await Send(reopened, freshSession,
                $"AcquireMailItem?mailNo={firstPurchase["no"]}&pickItemID=1000836&chosenType=0&cKey=point-first-new");
            var hero = freshHero["desc"]!["newHeroList"]![0]!;
            Assert.Equal(1000836, (int)hero["id"]!);
            Assert.Equal(70, (int)hero["lv"]!);
            Assert.Equal(7, (int)hero["pg"]!);
            Assert.All(hero["equipments"]!.AsArray(), x => Assert.Equal(25, (int)x!["id"]! % 100));
            var receipt = await Send(reopened, freshSession, "BuyGoods?goodsID=50992&purchseQty=1&cKey=points-legitimate-repeat");
            Assert.Equal(3, ItemQuantity(receipt, 365));
            Assert.Equal(9, (int)receipt["desc"]!["mC"]!);

            await store.ExecuteManagementAsync(freshSession.Binding.AccountId, "fixture", (account, _) =>
            {
                ShopPoints.SetBalance(account, 99);
                return new GameMasterMutation<bool>(true, "");
            });
            var beforeSelector = (await store.LoadGameAccountAsync(freshSession.Binding))!
                .Items.Where(x => x.ItemId == 1000001).Sum(x => x.Quantity);
            await Send(reopened, freshSession, "BuyGoods?goodsID=241078&pickItemID=1070001&cKey=bad-paid-choice", expectedError: 1);
            var chosen = await Send(reopened, freshSession, "BuyGoods?goodsID=241078&pickItemID=1000001&cKey=paid-choice");
            Assert.Equal(0, ItemQuantity(chosen, 365));
            Assert.Equal(200, (int)chosen["desc"]!["attachList"]![0]!["qty"]!);
            Assert.Equal(beforeSelector + 200, ItemQuantity(chosen, 1000001));
        }
        finally { RemoveDirectory(path); }
    }

    private static string Field(string html, string field) => WebUtility.HtmlDecode(
        Regex.Match(html, $"""name="{field}"[^>]*value="([^"]+)" """.TrimEnd()).Groups[1].Value);

    [Fact]
    public async Task NativeUseItemOpensPackagesAndWeightedEquipmentBoxesAtomically()
    {
        var path = TestDirectory();
        try
        {
            await using var host = new Host(path, new ShopClock());
            using var client = host.CreateClient();
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            var index = host.Services.GetRequiredService<ItemIndexContent>();
            var inventory = host.Services.GetRequiredService<RewardInventory>();
            await admin.CreateAsync("Item packages");
            var session = await admin.OpenSelectedGameSessionAsync();
            var boxes = new[] { 5014, 1056 }.Select(id => index.Items.Single(x => x.ItemId == id)).ToArray();
            Assert.All(boxes, x => Assert.True(inventory.CanAdd(x.ItemId)));
            var start = (await admin.LoadGameAccountAsync(session.Binding))!;
            var seeds = start.Items.Where(x => x.ItemId is 1000061 or 1020002)
                .GroupBy(x => x.ItemId).ToDictionary(x => x.Key, x => x.Sum(row => row.Quantity));
            await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                foreach (var box in boxes)
                    InventoryChanges.Add(account, box.ItemId, box.ItemType, box.MaxStack, 1);
                return new JsonObject();
            });
            var withBoxes = (await admin.LoadGameAccountAsync(session.Binding))!;
            var fixedSerial = withBoxes.Items.Single(x => x.ItemId == 5014).InstanceId;
            var randomSerial = withBoxes.Items.Single(x => x.ItemId == 1056).InstanceId;
            var use = $"UseItem?itemType=400&isn={fixedSerial}&cnt=1&cKey=open-package";
            var result = await Send(client, session, use);
            Assert.Equal(0, (int)result["desc"]!["itemQty"]!);
            Assert.Equal(seeds.GetValueOrDefault(1000061) + 30, ItemQuantity(result, 1000061));
            Assert.Equal(seeds.GetValueOrDefault(1020002) + 30, ItemQuantity(result, 1020002));
            Assert.True(JsonNode.DeepEquals(result, await Send(client, session, use)));

            var random = $"UseItem?itemType=300&isn={randomSerial}&cnt=1&cKey=open-random";
            var factory = host.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER abort_box BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture failure'); END");
            await Send(client, session, random, status: HttpStatusCode.BadRequest);
            Assert.Contains((await admin.LoadGameAccountAsync(session.Binding))!.Items, x => x.InstanceId == randomSerial);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER abort_box");
            var pulled = await Send(client, session, random);
            var item = pulled["desc"]!["updateItemList"]!.AsArray().Single(x => (int?)x?["id"] == 20005001)!;
            Assert.False(string.IsNullOrWhiteSpace((string?)item["opt"]));
            Assert.Equal(1, (int)item["qty"]!);
            Assert.DoesNotContain((await admin.LoadGameAccountAsync(session.Binding))!.Items,
                x => x.InstanceId == randomSerial || x.InstanceId == fixedSerial);
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task ExchangeEntrancesUseTheirOwnCurrencyAndCurrentResetRules()
    {
        var path = TestDirectory();
        var clock = new ShopClock { Now = new DateTimeOffset(2026, 12, 31, 14, 59, 59, TimeSpan.Zero) };
        try
        {
            await using var host = new Host(path, clock);
            using var client = host.CreateClient();
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            var tokens = host.Services.GetRequiredService<ItemIndexContent>().Items.Single(x => x.ItemId == 222);
            await admin.CreateAsync("Support and Otherworld");
            var session = await admin.OpenSelectedGameSessionAsync();
            await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                var profile = account.Progress.Single(x => x.Name == "accountInfo");
                var value = JsonNode.Parse(profile.ValueJson)!;
                value["chaoticStone"] = 10_000;
                profile.ValueJson = value.ToJsonString();
                account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "vip",
                    ValueJson = "{\"level\":12,\"current\":0,\"next\":0,\"unknown\":7}" });
                InventoryChanges.Add(account, 222, tokens.ItemType, tokens.MaxStack, 25_000);
                return new JsonObject();
            });
            var farming = await Send(client, session, "GetFarmingInfo?");
            Assert.Equal(10_000, (int)farming["desc"]!["chaoticStone"]!);
            Assert.NotEmpty(farming["desc"]!["fInfo"]!["rewardHeroList"]!.AsArray());
            var hero = await Send(client, session, "BuyGoods?goodsID=200001&purchseQty=2&cKey=support-hero");
            Assert.Equal(7200, (int)hero["desc"]!["chaoticStone"]!);
            Assert.Equal(20, ItemQuantity(hero, 1000011));
            var material = await Send(client, session, "BuyGoods?goodsID=210001&cKey=support-material");
            Assert.Equal(6450, (int)material["desc"]!["chaoticStone"]!);
            Assert.Equal(100, ItemQuantity(material, 1020001));
            const string cardRequest = "BuyGoods?goodsID=220001&cKey=support-card";
            var card = await Send(client, session, cardRequest);
            Assert.Equal(3700, (int)card["desc"]!["chaoticStone"]!);
            Assert.Equal(0, (int)card["desc"]!["isSendMail"]!);
            var cardRows = card["desc"]!["updateItemList"]!.AsArray().Where(x => (int?)x?["type"] == ComicCardService.ItemType).ToArray();
            Assert.Equal(10, cardRows.Length);
            Assert.Equal(10, cardRows.Select(x => (long)x!["isn"]!).Distinct().Count());
            Assert.All(cardRows, x =>
            {
                Assert.Equal(300000011, (int)x!["id"]!);
                Assert.InRange((int)x["enLv"]!, 1, 6);
                Assert.NotEmpty((string)x["opt"]!);
            });
            Assert.True(JsonNode.DeepEquals(card, await Send(client, session, cardRequest)));

            var entry = await Send(client, session, "GetWarZoneGoodsList?");
            Assert.Empty(entry["desc"]!["warZoneShopBuffList"]!.AsArray());
            Assert.False(entry["desc"]!.AsObject().ContainsKey("wzInfo"));
            var monthly = await Send(client, session, "BuyGoods?goodsID=380009&purchseQty=2&cKey=month");
            Assert.Equal(new[] { 11_000 }, monthly["desc"]!["updateItemList"]!.AsArray()
                .Where(x => (int?)x?["id"] == 222).Select(x => (int)x!["qty"]!).ToArray());
            Assert.Equal(11_000, (await admin.LoadGameAccountAsync(session.Binding))!.Items.Where(x => x.ItemId == 222).Sum(x => x.Quantity));
            Assert.Equal(600, ItemQuantity(monthly, 1330002));
            Assert.Equal(2, Count(monthly, "pll", 380009));
            Assert.Equal(clock.Now.AddSeconds(1).ToUnixTimeSeconds(), (long)monthly["desc"]!["plnat"]![0]!["naTime"]!);
            clock.Now = clock.Now.AddSeconds(1);
            var next = await Send(client, session, "BuyGoods?goodsID=380009&cKey=next-month");
            Assert.Equal(1, Count(next, "pll", 380009));
            var loaded = (await admin.LoadGameAccountAsync(session.Binding))!;
            Assert.DoesNotContain(loaded.Progress, x => x.Name is "fInfo" or "wzInfo");
            Assert.Equal(7, (int)JsonNode.Parse(loaded.Progress.Single(x => x.Name == "vip").ValueJson)!["unknown"]!);
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task ExistingStandaloneProductMailGrantsItsContentsOnFirstClaim()
    {
        var path = TestDirectory();
        try
        {
            await using var host = new Host(path, new ShopClock());
            using var client = host.CreateClient();
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            await admin.CreateAsync("Legacy standalone product");
            var session = await admin.OpenSelectedGameSessionAsync();
            const long number = 7_000_000_000_000_000_000;
            await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                ShopPoints.SetBalance(account, 99);
                account.Progress.Add(new AccountProgress
                {
                    AccountId = account.Id,
                    Name = "mailboxMessages",
                    ValueJson = """
                        [{"no":7000000000000000000,"sType":30,"st":0,"sNo":0,"aType":4,"aQty":200,
                          "aID":0,"kt":2147483647,"nm":"","mNo":241071,
                          "paidContents":[{"Type":4,"Value":0,"Quantity":200}]}]
                        """,
                });
                return new JsonObject();
            });
            var claim = $"AcquireMailItem?mailNo={number}&chosenType=2&cKey=legacy-standalone";
            var reply = await Send(client, session, claim);
            Assert.Equal(number, (long)reply["desc"]!["no"]!);
            Assert.Equal(200, Amount(reply, "gcashFree"));
            Assert.Equal(200, (int)Assert.Single(reply["desc"]!["attachList"]!.AsArray())!["qty"]!);
            Assert.True(JsonNode.DeepEquals(reply, await Send(client, session, claim)));
            Assert.Empty((await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray());
            const string buy = "BuyGoods?goodsID=241071&cKey=mini-shop-crystals";
            var purchase = await Send(client, session, buy);
            Assert.Equal(0, (int)purchase["desc"]!["isSendMail"]!);
            Assert.Equal(400, Amount(purchase, "gcashFree"));
            Assert.True(JsonNode.DeepEquals(purchase, await Send(client, session, buy)));
            Assert.DoesNotContain((await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray(),
                x => (int?)x?["sType"] == 30);
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task CancelledPrimeSelectionPostsOneClaimableSelector()
    {
        var path = TestDirectory();
        try
        {
            await using var host = new Host(path, new ShopClock());
            using var client = host.CreateClient();
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            await admin.CreateAsync("Prime selector");
            var session = await admin.OpenSelectedGameSessionAsync();
            await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                InventoryChanges.Add(account, 414, 601, 10_000, 50_000);
                return new JsonObject();
            });
            const string buy = "BuyGoods?goodsID=620003&pickItemID=0&guID=0&cKey=prime-cancel";
            var deferred = await Send(client, session, buy);
            Assert.Equal(1, (int)deferred["desc"]!["isSendMail"]!);
            Assert.Equal(49_740, ItemQuantity(deferred, 414));
            Assert.True(JsonNode.DeepEquals(deferred, await Send(client, session, buy)));
            var messages = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            var selector = Assert.Single(messages, x => (int?)x?["sType"] == 104)!;
            Assert.Equal(2310, (int)selector["aID"]!);
            Assert.Null(selector["shopChoices"]);
            var claim = $"AcquireMailItem?mailNo={selector["no"]}&pickItemID=505008201&chosenType=2&cKey=prime-select";
            var reward = await Send(client, session, claim);
            Assert.Equal(1, ItemQuantity(reward, 505008201));
            Assert.True(JsonNode.DeepEquals(reward, await Send(client, session, claim)));
        }
        finally { RemoveDirectory(path); }
    }

    private static async Task Seed(AccountAdministration admin, GameSession session, ItemIndexContent items) =>
        await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
        {
            account.Items.Clear();
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = 25_000;
            var profile = account.Progress.Single(x => x.Name == "accountInfo");
            var details = JsonNode.Parse(profile.ValueJson)!;
            details["friendshipPoint"] = 3000;
            profile.ValueJson = details.ToJsonString();
            var tokenType = items.Items.Single(x => x.ItemId == 116).ItemType;
            foreach (var (id, quantity) in new[] { (80000001, 1000), (80000002, 24000) })
                account.Items.Add(new AccountItem
                {
                    AccountId = account.Id, InstanceId = id, ItemId = 116, ItemType = tokenType,
                    Quantity = quantity, DetailsJson = "{}",
                });
            return new JsonObject();
        });

    private static int Amount(JsonObject reply, string wallet) => (int)reply["desc"]!["ugi"]![wallet]!;
    private static int ItemQuantity(JsonObject reply, int id) =>
        (int)reply["desc"]!["updateItemList"]!.AsArray().Single(x => (int?)x?["id"] == id)!["qty"]!;
    private static int Count(JsonObject reply, string field, int id) =>
        (int)reply["desc"]![field]!.AsArray().Single(x => (int?)x?["goodsID"] == id)!["cnt"]!;

    private static string TestDirectory() => Path.Combine(Path.GetTempPath(), "mff-shop-http", Guid.NewGuid().ToString("N"));
    private static void RemoveDirectory(string path)
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    private static async Task<JsonObject> Send(HttpClient client, GameSession session, string request,
        bool compressed = false, int expectedError = 0, HttpStatusCode status = HttpStatusCode.OK)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(request, session.PacketKey, session.Binding.Token)), "bin", "packet.bin");
        using var response = await client.PostAsync("/NM/FF", form);
        Assert.Equal(status, response.StatusCode);
        if (status != HttpStatusCode.OK) return new JsonObject();
        var reply = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), session.PacketKey, compressed))!.AsObject();
        Assert.Equal(expectedError, (int)reply["err"]!);
        return reply;
    }

    private sealed class ShopClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = BeforeReset;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Host(string path, ShopClock clock) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", path)
            .ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<ShopService>();
                services.AddSingleton(services => new ShopService(services.GetRequiredService<IHeroGrowthAccountStore>(),
                    services.GetRequiredService<ShopCatalog>().Offers, services.GetRequiredService<ItemIndexContent>(),
                    services.GetRequiredService<RewardInventory>(), services.GetRequiredService<EmblemService>(),
                    services.GetRequiredService<LocalShopConfiguration>().Redemption.Offers,
                    services.GetRequiredService<ShopRedemptionContent>().Progress,
                    services.GetRequiredService<MailboxService>(), services.GetRequiredService<NativeHeroShop>(), _ => 0,
                    heroRewards: services.GetRequiredService<CraftingHeroRewards>(), swords: services.GetRequiredService<SwordService>(),
                    jarvis: services.GetRequiredService<JarvisService>(), squads: services.GetRequiredService<SquadService>()));
                services.RemoveAll<ItemPackageService>();
                services.AddSingleton(services => new ItemPackageService(services.GetRequiredService<IHeroGrowthAccountStore>(),
                    services.GetRequiredService<RewardInventory>(), _ => 0));
            });
    }
}
