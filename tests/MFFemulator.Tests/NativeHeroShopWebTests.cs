using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class ShopWebTests
{
    private static readonly (int Goods, int Package, int Hero, int Group, int Cost)[] NativeHeroGoods =
    [
        (91170089, 10088, 1006901, 69, 2_000_000), (91170090, 10089, 1007301, 73, 2_000_000),
        (91170091, 10090, 1007401, 74, 2_000_000), (91170092, 10091, 1007701, 77, 2_000_000),
        (91170093, 10092, 1007601, 76, 2_000_000), (91170123, 10122, 1007501, 75, 2_600_000),
        (91170168, 10167, 1014201, 142, 2_000_000), (91170191, 10194, 1014001, 140, 2_600_000),
        (91170193, 10196, 1013901, 139, 2_000_000), (91170199, 10202, 1014101, 141, 2_600_000),
    ];

    [Fact]
    public async Task PermanentGoldHeroGoodsGrantAllTenStartingFormsAndPersist()
    {
        var path = TestDirectory();
        var clock = new ShopClock();
        var gold = 30_000_000;
        long agentExp;
        GameSession session;
        try
        {
            await using (var host = new Host(path, clock))
            using (var client = host.CreateClient())
            {
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                var growth = host.Services.GetRequiredService<HeroGrowthContent>();
                var catalog = host.Services.GetRequiredService<ShopCatalog>();
                await admin.CreateAsync("Gold hero shop");
                session = await admin.OpenSelectedGameSessionAsync();
                await SeedGold(admin, session, gold);
                agentExp = (long)HeroAgentGrowth.Snapshot((await admin.LoadGameAccountAsync(session.Binding))!, growth)["agge"]!;

                var list = (await Send(client, session, "GetGoodsList?shopVersion=0", compressed: true))["desc"]!;
                Assert.Contains(list["shopMenu"]!.AsArray(), row => (int?)row?["smca"] == 17 && (int?)row?["smid"] == 10801);
                var visible = list["goodsList"]!.AsArray().Where(row => (int?)row?["cate"] == 17 && (int?)row?["pT"] == 2)
                    .ToDictionary(row => (int)row!["id"]!, row => row!);
                Assert.Equal(NativeHeroGoods.Select(x => x.Goods), visible.Keys.Order());
                foreach (var (goods, package, hero, group, cost) in NativeHeroGoods)
                {
                    Assert.Equal(package, (int)visible[goods]["gV"]!);
                    Assert.Equal(1, (int)visible[goods]["lbc"]!);
                    Assert.Equal(cost, (int)visible[goods]["price"]!);
                    Assert.Equal(group, catalog.Offers[goods].NativeHero!.Group);
                    var purchase = await Send(client, session, HeroPurchase(goods));
                    var desc = purchase["desc"]!;
                    gold -= cost;
                    Assert.Equal(gold, Amount(purchase, "gcoin"));
                    Assert.Equal(1, Count(purchase, "pll", goods));
                    var acquired = Assert.Single(desc["newHeroList"]!.AsArray())!;
                    Assert.Equal(hero, (long)acquired["id"]!);
                    Assert.True(JsonNode.DeepEquals(growth.Summons[group].Hero, acquired));
                    Assert.Equal(735, growth.AgentGrowth["2:1"]);
                    agentExp += 735;
                    Assert.Equal(agentExp, (long)desc["aro"]!["agge"]!);
                    var reward = Assert.Single(desc["attachedItemList"]!.AsArray())!;
                    Assert.Equal(200, (int)reward["type"]!);
                    Assert.Equal(hero, (int)reward["value"]!);
                    Assert.Empty(desc["updateItemList"]!.AsArray());
                }
                await Send(client, session, HeroPurchase(NativeHeroGoods[0].Goods, "new-key"), expectedError: 1);

                // Give the owned hero a later state to verify a retry neither charges nor repaints an old level.
                await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    account.Characters.Single(row => row.CharacterId == NativeHeroGoods[0].Hero).Level = 2;
                    return new();
                });
                var retry = await Send(client, session, HeroPurchase(NativeHeroGoods[0].Goods));
                Assert.Equal(gold, Amount(retry, "gcoin"));
                Assert.Equal(2, (int)retry["desc"]!["newHeroList"]![0]!["lv"]!);
                Assert.Equal(agentExp, (long)retry["desc"]!["aro"]!["agge"]!);
                Assert.All(NativeHeroGoods, x => Assert.Equal(1, Count(retry, "pll", x.Goods)));
            }

            clock.Now = BeforeReset.AddDays(40);
            await using var restarted = new Host(path, clock);
            using var reopened = restarted.CreateClient();
            var login = (await Send(reopened, session, "Login?", compressed: true))["desc"]!;
            foreach (var (_, _, hero, _, _) in NativeHeroGoods)
                Assert.Contains(login["heroList"]!.AsArray(), row => (long?)row?["id"] == hero);
            Assert.Equal(agentExp, (long)login["aro"]!["agge"]!);
            var counts = await Send(reopened, session, "Login2?", compressed: true);
            Assert.All(NativeHeroGoods, x => Assert.Equal(1, Count(counts, "pll", x.Goods)));
            Assert.Equal(gold, Amount(await Send(reopened, session, HeroPurchase(NativeHeroGoods[0].Goods)), "gcoin"));
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task NativeHeroPurchaseRollsBackWalletRosterAgentAndLimitOnFailedReceipt()
    {
        var path = TestDirectory();
        var (goods, _, hero, _, cost) = NativeHeroGoods[0];
        const int startingGold = 5_000_000;
        try
        {
            await using var host = new Host(path, new ShopClock());
            using var client = host.CreateClient();
            var admin = host.Services.GetRequiredService<AccountAdministration>();
            await admin.CreateAsync("Gold shop rollback");
            var session = await admin.OpenSelectedGameSessionAsync();
            await SeedGold(admin, session, startingGold);
            var growth = host.Services.GetRequiredService<HeroGrowthContent>();
            var before = (await admin.LoadGameAccountAsync(session.Binding))!;
            var agent = HeroAgentGrowth.Snapshot(before, growth);
            await Send(client, session, HeroPurchase(goods) + "&purchseQty=2", expectedError: 1);
            var factory = host.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER abort_native_hero BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture failure'); END");
            await Send(client, session, HeroPurchase(goods), status: HttpStatusCode.BadRequest);
            var rolledBack = (await admin.LoadGameAccountAsync(session.Binding))!;
            Assert.Equal(startingGold, rolledBack.Balances.Single(row => row.Resource == "gcoin").Amount);
            Assert.DoesNotContain(rolledBack.Characters, row => row.CharacterId == hero);
            Assert.True(JsonNode.DeepEquals(agent, HeroAgentGrowth.Snapshot(rolledBack, growth)));
            Assert.DoesNotContain(rolledBack.Progress, row => row.Name == "shopPurchases");
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER abort_native_hero");
            var purchased = await Send(client, session, HeroPurchase(goods));
            Assert.Equal(startingGold - cost, Amount(purchased, "gcoin"));

            var otherId = await admin.CreateAsync("Gold shop isolated");
            await admin.SelectAsync(otherId);
            var other = await admin.OpenSelectedGameSessionAsync();
            await SeedGold(admin, other, cost);
            var otherReply = await Send(client, other, HeroPurchase(goods));
            Assert.Equal(0, Amount(otherReply, "gcoin"));
            Assert.Equal(hero, (int)otherReply["desc"]!["newHeroList"]![0]!["id"]!);
            Assert.Equal(1, Count(otherReply, "pll", goods));
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task DuplicateGoldHeroPurchaseAddsCurrentRefundAndPreservesOwnedHeroAndUniform()
    {
        var path = TestDirectory();
        var clock = new ShopClock();
        var (goods, _, _, group, cost) = NativeHeroGoods[0];
        const int initialGold = 3_000_000;
        const int outfitGroup = 10100069;
        const long fragmentSerial = 60_020_033;
        var request = HeroPurchase(goods);
        GameSession session;
        int fragment;
        int expectedTotal;
        JsonObject originalHero;
        JsonObject originalAgent;
        string originalCostumes;
        try
        {
            await using (var host = new Host(path, clock))
            using (var client = host.CreateClient())
            {
                var admin = host.Services.GetRequiredService<AccountAdministration>();
                var growth = host.Services.GetRequiredService<HeroGrowthContent>();
                var summon = growth.Summons[group];
                fragment = summon.MaterialId;
                expectedTotal = 13 + summon.RefundQuantity;
                Assert.Equal(8, summon.RefundQuantity);
                Assert.Equal(10, summon.Quantity);
                var content = host.Services.GetRequiredService<HigherGrowthContent>();
                var costume = host.Services.GetRequiredService<UniformContent>().At(outfitGroup, 6)!;
                var outfit = content.Heroes.Values.Single(row => row.Group == group && row.Uniform == outfitGroup &&
                    row.Tier == 2 && row.Grade == 6);
                await admin.CreateAsync("Gold shop duplicate");
                session = await admin.OpenSelectedGameSessionAsync();
                await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    var value = summon.Hero.DeepClone().AsObject();
                    foreach (var field in new[] { "id", "lv", "exp" }) value.Remove(field);
                    value["aLv"] = 5;
                    value["cosID"] = costume.Item;
                    value["grade"] = outfit.Grade;
                    value["mLv"] = outfit.MaximumLevel;
                    value["skill"] = new JsonArray(outfit.Skills.Take(6).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
                    value["imported"] = true;
                    account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = outfit.Id,
                        Level = 54, Experience = 150, DetailsJson = value.ToJsonString() });
                    var costumes = account.Progress.Single(row => row.Name == "costumeInfo");
                    var owned = JsonNode.Parse(costumes.ValueJson)!.AsArray();
                    owned.Add(new JsonObject { ["gid"] = group, ["cosGID"] = outfitGroup,
                        ["cosID"] = costume.Item, ["cosGrade"] = costume.Grade, ["equipYN"] = 1,
                        ["cosExp"] = 0, ["cosOpts"] = "0-0-0,0-0-0,0-0-0,0-0-0,0-0-0", ["imported"] = true });
                    costumes.ValueJson = owned.ToJsonString();
                    account.Balances.Single(row => row.Resource == "gcoin").Amount = initialGold;
                    foreach (var item in account.Items.Where(item => item.ItemId == fragment).ToArray()) account.Items.Remove(item);
                    account.Items.Add(new AccountItem { AccountId = account.Id, ItemId = fragment, ItemType = summon.MaterialType,
                        InstanceId = fragmentSerial, Quantity = 13, DetailsJson = "{}" });
                    return new();
                });
                var initial = (await admin.LoadGameAccountAsync(session.Binding))!;
                originalHero = HeroGrowthService.Snapshot(initial.Characters.Single(row => row.CharacterId == outfit.Id));
                originalAgent = HeroAgentGrowth.Snapshot(initial, growth);
                originalCostumes = initial.Progress.Single(row => row.Name == "costumeInfo").ValueJson;

                var purchase = await Send(client, session, request);
                var desc = purchase["desc"]!;
                Assert.Equal(initialGold - cost, Amount(purchase, "gcoin"));
                Assert.Equal(1, Count(purchase, "pll", goods));
                Assert.Null(desc["newHeroList"]);
                Assert.Null(desc["aro"]);
                var reward = Assert.Single(desc["attachedItemList"]!.AsArray())!;
                Assert.Equal((100, fragment, 8), ((int)reward["type"]!, (int)reward["value"]!, (int)reward["qty"]!));
                Assert.Equal(expectedTotal, ItemQuantity(purchase, fragment));
                Assert.Equal(fragmentSerial, (long)Assert.Single(desc["updateItemList"]!.AsArray())!["isn"]!);
                Assert.True(JsonNode.DeepEquals(purchase, await Send(client, session, request)));
                await Send(client, session, HeroPurchase(goods, "second"), expectedError: 1);

                await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    account.Items.Single(item => item.InstanceId == fragmentSerial).Quantity += 4;
                    return new();
                });
                expectedTotal += 4;
                var delayed = await Send(client, session, request);
                Assert.Equal(expectedTotal, ItemQuantity(delayed, fragment));
                Assert.True(JsonNode.DeepEquals(reward, Assert.Single(delayed["desc"]!["attachedItemList"]!.AsArray())));
                Assert.Null(delayed["desc"]!["newHeroList"]);

                var otherId = await admin.CreateAsync("Gold shop no owned hero");
                await admin.SelectAsync(otherId);
                var other = await admin.OpenSelectedGameSessionAsync();
                await SeedGold(admin, other, cost);
                var fresh = await Send(client, other, request);
                Assert.Equal(0, Amount(fresh, "gcoin"));
                Assert.Equal(1, Count(fresh, "pll", goods));
                Assert.Equal(group, (int)Assert.Single(fresh["desc"]!["newHeroList"]!.AsArray())!["gid"]!);
                Assert.Empty(fresh["desc"]!["updateItemList"]!.AsArray());
            }

            await using var restarted = new Host(path, clock);
            using var reopened = restarted.CreateClient();
            var login = (await Send(reopened, session, "Login?", compressed: true))["desc"]!;
            Assert.True(JsonNode.DeepEquals(originalHero, Assert.Single(login["heroList"]!.AsArray(), row => (int?)row?["gid"] == group)));
            Assert.True(JsonNode.DeepEquals(originalAgent, login["aro"]));
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(originalCostumes), login["costumeInfo"]));
            var stack = Assert.Single(login["inventory"]!.AsArray(), item => (int?)item?["id"] == fragment)!;
            Assert.Equal(expectedTotal, (int)stack["qty"]!);
            Assert.Equal(1, Count(await Send(reopened, session, "Login2?", compressed: true), "pll", goods));
            var retry = await Send(reopened, session, request);
            Assert.Equal(initialGold - cost, Amount(retry, "gcoin"));
            Assert.Equal(expectedTotal, ItemQuantity(retry, fragment));
        }
        finally { RemoveDirectory(path); }
    }

    private static string HeroPurchase(int goods, string token = "fixture") => $"BuyGoods?goodsID={goods}&guID=0&cKey={token}-{goods}";

    private static async Task SeedGold(AccountAdministration admin, GameSession session, int gold) =>
        await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
        {
            account.Balances.Single(row => row.Resource == "gcoin").Amount = gold;
            return new();
        });
}
