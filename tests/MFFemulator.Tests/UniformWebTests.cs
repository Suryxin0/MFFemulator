using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MFFemulator.Tests;

public sealed partial class UniformWebTests
{
    private const int MainUniform = 10100001;
    private const int LinkedUniform = 10100015;
    private const int Seasonal = 10200088;
    private const int SeasonalToken = 449;
    private const long Now = 1797552000; // 2026-12-18 UTC, within the observed 449 offer window.
    private static readonly string Content = Path.Combine(AppContext.BaseDirectory, "content", "12.4.1");

    [Fact]
    public void CataloguePreservesSeparateCrystalGoldAndSeasonalGoods()
    {
        var heroes = HigherGrowthContent.Load(Path.Combine(Content, "higher-growth-content.json"));
        var rules = UniformContent.Load(Path.Combine(Content, "uniform-content.json"), heroes);
        var shop = UniformShopContent.Load(Path.Combine(Content, "uniform-shop.json"), rules);
        Assert.Equal(604 * 6, rules.Upgrades.Count);
        Assert.Equal("1796814979", shop.ShopVersion);
        Assert.Equal(1026, shop.Goods.Count);
        Assert.Equal(437, shop.Goods.Values.Count(x => x.PriceType == 1));
        Assert.Equal(137, shop.Goods.Values.Count(x => x.PriceType == 2));
        Assert.Equal(452, shop.Goods.Values.Count(x => x.PriceType == 100));
        Assert.All(shop.Goods.Values.Where(x => x.Group == Seasonal), x => Assert.Equal(100, x.PriceType));
        Assert.True(shop.Goods[72234].IsOpen(Now));
        Assert.Equal(SeasonalToken, shop.Goods[72234].PriceItem);
        Assert.False(shop.Goods[70234].IsOpen(Now));
        Assert.False(shop.Goods[72234].IsOpen(shop.Goods[72234].Ends));
        Assert.Equal((700L, true), shop.Goods[70183].Quote(Now, eligible: true));
        Assert.Equal((1750L, false), shop.Goods[70183].Quote(Now, eligible: false));
        Assert.Equal(10800001, rules.Synergy[10700001]);
        Assert.Equal((1050L, false), shop.Goods[70184].Quote(Now, eligible: false, rules.SynergyDiscount));
    }

    [Fact]
    public async Task FullUniformRoundTripWithMaterialTicketAndOptionLinkPersists()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-uniform-http", Guid.NewGuid().ToString("N"));
        GameSession session;
        JsonObject bought;
        const string linkRequest = "BuyGoods?goodsID=70073&cKey=linked-purchase";
        try
        {
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                await admin.CreateAsync("Uniform A");
                session = await admin.OpenSelectedGameSessionAsync();
                var content = server.Services.GetRequiredService<UniformContent>();
                var heroes = server.Services.GetRequiredService<HigherGrowthContent>();
                var itemIndex = server.Services.GetRequiredService<ItemIndexContent>();
                var row = content.At(MainUniform, 1)!;
                var chip = content.Consumables.First(x => x.Value.Type == 303);
                var ticket = content.Consumables.First(x => x.Value.Type == 318 && x.Value.Value == 6);
                var chipQuantity = (row.Exp + chip.Value.Value - 1) / chip.Value.Value;
                await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    AddHero(account, heroes, 15);
                    AddHero(account, heroes, 88);
                    var list = account.Progress.Single(x => x.Name == "costumeInfo");
                    var uniforms = JsonNode.Parse(list.ValueJson)!.AsArray();
                    uniforms[0]!["unrecognized"] = new JsonObject { ["preserved"] = true };
                    list.ValueJson = uniforms.ToJsonString();
                    var profile = account.Progress.Single(x => x.Name == "accountInfo");
                    var p = JsonNode.Parse(profile.ValueJson)!;
                    p["repHeroId"] = Hero(account, 1).CharacterId;
                    p["heroID"]![0] = Hero(account, 1).CharacterId;
                    profile.ValueJson = p.ToJsonString();
                    account.Balances.Single(x => x.Resource == "gcoin").Amount = 9_000_000;
                    account.Balances.Single(x => x.Resource == "gcashFree").Amount = 10_000;
                    account.Items.Clear();
                    foreach (var id in row.Materials.Where(x => x.Id > 0).Select(x => x.Id).Concat([chip.Key, ticket.Key, 385]))
                    {
                        var item = itemIndex.Items.Single(x => x.ItemId == id);
                        account.Items.Add(new AccountItem { AccountId = account.Id, ItemId = id, ItemType = item.ItemType,
                            InstanceId = Serial(id), Quantity = 10000, DetailsJson = "{\"lockYN\":0}" });
                    }
                    return new JsonObject();
                });
                var goods = await Send(client, session, "GetGoodsList?shopVersion=0", compressed: true);
                var shopVersion = (string?)goods["desc"]!["shopVersion"];
                Assert.Equal(server.Services.GetRequiredService<ShopCatalog>().Version, shopVersion);
                Assert.Contains(goods["desc"]!["goodsList"]!.AsArray(), x => (int?)x?["id"] == 72234 && (int?)x?["pID"] == SeasonalToken);
                var officialCache = await Send(client, session, "GetGoodsList?shopVersion=1796814979", compressed: true);
                Assert.True(JsonNode.DeepEquals(goods["desc"], officialCache["desc"]));
                var oldLocalCache = await Send(client, session, "GetGoodsList?shopVersion=1", compressed: true);
                Assert.True(JsonNode.DeepEquals(goods["desc"], oldLocalCache["desc"]));
                var unchanged = await Send(client, session, $"GetGoodsList?shopVersion={shopVersion}", compressed: true);
                Assert.Null(unchanged["desc"]!["goodsList"]);
                var rotation = await Send(client, session, "GetRotationGoodsList?");
                Assert.Empty(rotation["desc"]!["rotationGoodsList"]!.AsArray());

                var initial = (await admin.LoadGameAccountAsync(session.Binding))!;
                var old = Hero(initial, 1).CharacterId;
                var bare = await Send(client, session, $"EquipCostume?heroGroupID=1&heroID={old}&costumeID=0&cKey=base");
                var baseId = (long)bare["desc"]!["id"]!;
                Assert.Equal(0, heroes.Heroes[baseId].Uniform);
                var equipped = await Send(client, session, $"EquipCostume?heroGroupID=1&heroID={baseId}&costumeID={MainUniform}&cKey=outfit");
                var equippedId = (long)equipped["desc"]!["id"]!;
                Assert.Equal(MainUniform, heroes.Heroes[equippedId].Uniform);
                Assert.Equal(equippedId, (long)equipped["desc"]!["deck"]![0]!);
                Assert.Equal(6, equipped["desc"]!["skill"]!.AsArray().Count);
                var exp = await Send(client, session, $"UseItem?type=1&itemType=303&cnt={chipQuantity}&cKey=chips&data=" +
                    Encoded($"1-{MainUniform}-{Serial(chip.Key)}-{chipQuantity}"));
                Assert.Equal(row.Exp, (long)exp["desc"]!["cos"]!["cosExp"]!);
                Assert.Equal(10000 - chipQuantity, (long)exp["desc"]!["item"]![0]!["qty"]!);
                var mtrl = Encoded(string.Join(',', row.Materials.Select(x => x.Id == 0 ? "0-0" : $"{Serial(x.Id)}-{x.Count}")));
                var promote = await Send(client, session, $"UpgradeCostume?heroGroupID=1&costumeID={MainUniform}&mtrl={mtrl}&cKey=material");
                var second = content.At(MainUniform, 2)!;
                Assert.Equal(second.Item, (int)promote["desc"]!["cosID"]!);
                Assert.Equal("0-0-0", (string?)promote["desc"]!["cosOpts"]);
                Assert.Equal(9_000_000 - row.Coin, (long)promote["desc"]!["ugi"]!["gcoin"]!);

                bought = await Send(client, session, linkRequest);
                var newCostume = bought["desc"]!["newCostume"]![0]!;
                Assert.Equal(LinkedUniform, (int)newCostume["cosID"]!);
                Assert.Equal(second.Item, (int)newCostume["upCosList"]![0]!["cosID"]!);
                Assert.NotEqual("0-0-0", (string?)newCostume["upCosList"]![0]!["cosOpts"]);
                var reroll = await Send(client, session,
                    $"ChangeCostumeOption?heroGroupID=1&costumeID={second.Item}&cosOptNo=1&cKey=option");
                Assert.Equal((long)bought["desc"]!["ugi"]!["gcoin"]! - second.OptionCost, (long)reroll["desc"]!["ugi"]!["gcoin"]!);
                var advanced = await Send(client, session,
                    $"UseItem?isn={Serial(ticket.Key)}&itemType=318&heroGroupID=1&costumeID={second.Item}&cKey=ticket");
                Assert.Equal(content.At(MainUniform, 6)!.Item, (int)advanced["desc"]!["cosID"]!);
                Assert.Equal(5, ((string)advanced["desc"]!["cosOpts"]!).Split(',').Length);
                Assert.Equal(9999, (int)advanced["desc"]!["item"]![0]!["qty"]!);

                var expired = await Send(client, session, "BuyGoods?goodsID=70234&cKey=expired", expected: 1);
                Assert.NotNull(expired);
                await Send(client, session, "BuyGoods?goodsID=72234&purchseQty=1&cKey=wrong-token", expected: 1);
                // Abundant crystals and a historical holiday token cannot pay the active seasonal offer.
                await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    var item = itemIndex.Items.Single(x => x.ItemId == SeasonalToken);
                    account.Items.Add(new AccountItem { AccountId = account.Id, ItemId = SeasonalToken, ItemType = item.ItemType,
                        InstanceId = Serial(SeasonalToken), Quantity = 1, DetailsJson = "{}" });
                    return new JsonObject();
                });
                var seasonal = await Send(client, session, "BuyGoods?goodsID=72234&purchseQty=1&cKey=seasonal");
                Assert.Equal(Seasonal, (int)seasonal["desc"]!["newCostume"]![0]!["cosID"]!);
                Assert.Equal(10000, (int)seasonal["desc"]!["ugi"]!["gcashFree"]!);
                Assert.Equal(0, (int)seasonal["desc"]!["item"]![0]!["qty"]!);
                Assert.Equal(SeasonalToken, (int)seasonal["desc"]!["item"]![0]!["id"]!);
                await Send(client, session, "BuyGoods?goodsID=72234&cKey=already-owned", expected: 1);
            }

            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                Assert.True(JsonNode.DeepEquals(bought, await Send(client, session, linkRequest)));
                var login = await Send(client, session, "Login?", compressed: true);
                var hero = login["desc"]!["heroList"]!.AsArray().Single(x => (int?)x?["gid"] == 1)!;
                var uniforms = login["desc"]!["costumeInfo"]!.AsArray();
                var uniform = uniforms.Single(x => (int?)x?["cosGID"] == MainUniform)!;
                Assert.Equal(6, (int)uniform["cosGrade"]!);
                Assert.True((bool)uniform["unrecognized"]!["preserved"]!);
                Assert.Equal((int)uniform["cosID"]!, (int)hero["cosID"]!);
                Assert.Equal((long)hero["id"]!, (long)login["desc"]!["accountInfo"]!["repHeroId"]!);
                Assert.DoesNotContain(login["desc"]!["inventory"]!.AsArray(), x => (int?)x?["id"] == SeasonalToken);
            }
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task MissingOwnershipIsNotGrantedAndReceiptFailureRollsBackCrystalPurchase()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-uniform-rollback", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            var selected = await admin.CreateAsync("Legacy account without saved uniforms");
            var legacy = await admin.OpenSelectedGameSessionAsync();
            const string buy = "BuyGoods?goodsID=70183&cKey=crystal-purchase";
            var original = (await admin.LoadGameAccountAsync(legacy.Binding))!;
            var oldId = Hero(original, 1).CharacterId;
            await admin.ExecuteAsync<JsonObject>(legacy.Binding, (a, _) =>
            {
                a.Progress.Remove(a.Progress.Single(x => x.Name == "costumeInfo"));
                a.Balances.Single(x => x.Resource == "gcashFree").Amount = 500;
                a.Balances.Single(x => x.Resource == "gcashPay").Amount = 1800;
                return new JsonObject();
            });
            await Send(client, legacy, $"EquipCostume?heroGroupID=1&heroID={oldId}&costumeID={MainUniform}&cKey=no", expected: 1);
            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER abort_uniform BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture failure'); END");
            await Send(client, legacy, buy, expectedStatus: System.Net.HttpStatusCode.BadRequest);
            var after = (await admin.LoadGameAccountAsync(legacy.Binding))!;
            Assert.Equal(oldId, Hero(after, 1).CharacterId);
            Assert.DoesNotContain(after.Progress, x => x.Name == "costumeInfo");
            Assert.Equal(500, after.Balances.Single(x => x.Resource == "gcashFree").Amount);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER abort_uniform");
            var purchase = await Send(client, legacy, buy);
            Assert.Equal(0, (int)purchase["desc"]!["ugi"]!["gcashFree"]!);
            Assert.Equal(1600, (int)purchase["desc"]!["ugi"]!["gcashPay"]!);
            Assert.Equal(0, (int)purchase["desc"]![UniformService.FirstPurchaseField]!);
            var login2 = await Send(client, legacy, "Login2?", compressed: true);
            Assert.Equal(0, (int)login2["desc"]![UniformService.FirstPurchaseField]!);
            var owned = JsonNode.Parse((await admin.LoadGameAccountAsync(legacy.Binding))!.Progress.Single(x => x.Name == "costumeInfo").ValueJson)!.AsArray();
            Assert.Equal(10700001, (int)Assert.Single(owned)!["cosGID"]!);
            var companion = await Send(client, legacy, "BuyGoods?goodsID=70184&cKey=companion");
            Assert.Equal(550, (int)companion["desc"]!["ugi"]!["gcashPay"]!);

            var another = await admin.CreateAsync("Other account");
            Assert.NotEqual(selected, another);
            await admin.SelectAsync(another);
            var isolated = await admin.OpenSelectedGameSessionAsync();
            await admin.ExecuteAsync<JsonObject>(isolated.Binding, (a, _) =>
            {
                a.Balances.Single(x => x.Resource == "gcashFree").Amount = 0;
                a.Balances.Single(x => x.Resource == "gcashPay").Amount = 0;
                return new JsonObject();
            });
            await Send(client, isolated, buy, expected: 1); // not enough crystals; must not replay the first account
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    private static void AddHero(Account account, HigherGrowthContent data, int group, int tier = 1)
    {
        var form = data.Heroes.Values.Single(x => x.Group == group && x.Grade == 6 && x.Tier == tier && x.Uniform == 0);
        account.Characters.Add(new AccountCharacter
        {
            AccountId = account.Id, CharacterId = form.Id, Level = 60,
            DetailsJson = new JsonObject { ["gid"] = group, ["cosID"] = 0, ["grade"] = 6,
                ["skill"] = new JsonArray(form.Skills.Take(6).Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()) }.ToJsonString(),
        });
    }

    private static AccountCharacter Hero(Account account, int group) =>
        account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == group);
    private static string Encoded(string text) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(text)));
    private static long Serial(int id) => 50000000 + id;

    private static async Task<JsonObject> Send(HttpClient client, GameSession session, string request, bool compressed = false,
        int expected = 0, System.Net.HttpStatusCode expectedStatus = System.Net.HttpStatusCode.OK)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(request, session.PacketKey, session.Binding.Token)), "bin", "packet.bin");
        using var response = await client.PostAsync("/NM/FF", form);
        Assert.Equal(expectedStatus, response.StatusCode);
        if (expectedStatus != System.Net.HttpStatusCode.OK) return new JsonObject();
        var result = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), session.PacketKey, compressed))!.AsObject();
        Assert.True((int)result["err"]! == expected, $"{request.Split('?')[0]}: {result}");
        return result;
    }
    private sealed class Server(string path) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", path)
            .ConfigureServices(services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider, FixedTime>(); });
    }
    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Now);
    }
}
