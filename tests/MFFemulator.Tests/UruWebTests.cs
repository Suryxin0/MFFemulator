using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.DevTools;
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

public sealed class UruWebTests
{
    private static readonly string Content = Path.Combine(AppContext.BaseDirectory, "content", "12.4.1");

    [Fact]
    public void HistoricalWeightsCannotBeLoadedForAnotherCandidateSet()
    {
        var index = ItemIndexContent.Load(Path.Combine(Content, "item-index.json.gz"));
        var equipment = EquipmentContent.Load(Path.Combine(Content, "equipment-content.json"));
        var current = UruContent.Load(Path.Combine(Content, "uru-content.json"), equipment, index);
        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(Content, "uru-compose-weights.json")))!;
        var path = Path.GetTempFileName();
        try
        {
            config["same"]!["30000504"] = config["batch"]!["4"]!.DeepClone();
            File.WriteAllText(path, config.ToJsonString());
            Assert.Throws<InvalidDataException>(() => UruComposeContent.Load(path, current));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task EquipTicketReplaceUnequipSellAndReplayKeepTheSlotAmplification()
    {
        var path = TestPath();
        GameSession session;
        JsonObject originalUnequip;
        const string unequipRequest = "UnequipUru?heroGroupID=1&equipType=1&slotNo=0&cKey=unequip";
        try
        {
            await DevelopmentScenarios.CreateAsync(path, Content, uru: true);
            await using (var server = new Server(path, _ => 0))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                session = await accounts.OpenSelectedGameSessionAsync();
                var state = (await accounts.LoadGameAccountAsync(session.Binding))!;
                var first = Item(state, 30000104);
                var second = Item(state, 31000208);
                var ticket = Item(state, 3371);
                var initialCrystal = Balance(state, "gcashFree");
                var initialGold = Balance(state, "gcoin");
                var locked = await Send(client, session, $"ItemLockAndUnLock?isn={first.InstanceId}&ltype=1&cKey=lock");
                Assert.Equal(1, (int)locked["desc"]!["lockYN"]!);
                var amplified = await Send(client, session, $"UseItem?itemType=341&heroGroupID=1&equipType=1&isn={ticket.InstanceId}&cKey=ticket");
                Assert.All(amplified["desc"]!["uru"]!.AsArray(), x => Assert.True((bool)x!["amp"]!));
                Assert.Equal(ticket.Quantity - 1, (long)amplified["desc"]!["updateItemList"]![0]!["qty"]!);
                var low = await Send(client, session, "AMPUru?heroGroupID=1&equipType=1&cnt=10&cKey=low");
                Assert.Equal(10, low["desc"]!["loopRet"]!.AsArray().Count);
                Assert.False((bool)low["desc"]!["changed"]!);
                Assert.Equal(initialGold - 300000, (long)low["desc"]!["ugi"]!["gcoin"]!);
                var wear = await Send(client, session, $"EquipUru?heroGroupID=1&equipType=1&slotNo=0&isn={first.InstanceId}&cKey=wear");
                Assert.Equal(first.ItemId, (int)wear["desc"]!["uru"]![0]!["id"]!);
                Assert.Equal(first.Quantity - 1, (long)wear["desc"]!["qty"]!);
                var swap = await Send(client, session, $"EquipUru?heroGroupID=1&equipType=1&slotNo=0&isn={second.InstanceId}&cKey=swap");
                Assert.True((bool)swap["desc"]!["uru"]![0]!["amp"]!);
                Assert.Equal(second.ItemId, (int)swap["desc"]!["uru"]![0]!["id"]!);
                Assert.Contains(swap["desc"]!["updateItemList"]!.AsArray(),
                    x => (int?)x?["id"] == first.ItemId && (long?)x?["qty"] == first.Quantity);
                originalUnequip = await Send(client, session, unequipRequest);
                Assert.Equal(second.ItemId, (int)originalUnequip["desc"]!["itemID"]!);
                Assert.Equal(second.Quantity, (long)originalUnequip["desc"]!["qty"]!);
                Assert.Equal(initialCrystal - 220, (long)originalUnequip["desc"]!["ugi"]!["gcashFree"]!);
                var sale = await Send(client, session,
                    $"SellSeveralItems?isnList={Encode($"{first.InstanceId}:3")}&cKey=sale");
                Assert.Equal(first.Quantity - 3, (long)sale["desc"]!["success"]![0]!["itemQty"]!);
                Assert.Equal(initialGold - 300000 + 120, (long)sale["desc"]!["coin"]!);
            }
            await using (var server = new Server(path, _ => throw new InvalidOperationException("Replay must not roll")))
            {
                using var client = server.CreateClient();
                Assert.True(JsonNode.DeepEquals(originalUnequip, await Send(client, session, unequipRequest)));
                var login = await Send(client, session, "Login?", compressed: true);
                var captain = login["desc"]!["heroList"]!.AsArray().Single(x => (int?)x?["gid"] == 1)!;
                var slot = captain["equipments"]![0]!["uru"]![0]!;
                Assert.True((bool)slot["amp"]!);
                Assert.Equal(0, (int)slot["id"]!);
            }
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public async Task InventoryAndMountedAwakeningCoverEngravingJackpotAndFailure()
    {
        var path = TestPath();
        try
        {
            await DevelopmentScenarios.CreateAsync(path, Content, uru: true);
            var rolls = new Queue<int>([999999, 999999, 0, 0]);
            await using var server = new Server(path, _ => rolls.Dequeue());
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            var session = await accounts.OpenSelectedGameSessionAsync();
            var state = (await accounts.LoadGameAccountAsync(session.Binding))!;
            var blessing = Item(state, 31000106);
            var engraved = Item(state, 31000107);
            var material = Item(state, 30000306);
            var dust = Item(state, 304);
            var reply = await Send(client, session,
                $"AwakenUru?targetUruIsn={blessing.InstanceId}&materialUruIsn={material.InstanceId}&cKey=engrave");
            var desc = reply["desc"]!;
            Assert.Equal(31000107, (int)desc["attachList"]![0]!["value"]!);
            Assert.Equal(dust.Quantity - 250, (long)desc["updateItemList"]![0]!["qty"]!);
            const string failure = "engraved-fail";
            reply = await Send(client, session,
                $"AwakenUru?targetUruIsn={engraved.InstanceId}&materialUruIsn={material.InstanceId}&cKey={failure}");
            Assert.Equal(31000107, (int)reply["desc"]!["attachList"]![0]!["value"]!);
            Assert.Equal(2, reply["desc"]!["updateItemList"]!.AsArray().Count);
            await Send(client, session, $"AwakenUru?targetUruIsn={blessing.InstanceId}&materialUruIsn={blessing.InstanceId}&cKey=same-stack");
            await Send(client, session,
                $"EquipUru?heroGroupID=1&equipType=1&slotNo=2&isn={engraved.InstanceId}&cKey=wear-for-awake");
            reply = await Send(client, session,
                $"AwakenEquipUru?heroGroupID=1&equipmentType=1&slot=2&materialUruIsn={material.InstanceId}&cKey=wear-awake");
            Assert.Equal(31000108, (int)reply["desc"]!["uru"]![2]!["id"]!);
            Assert.Equal(2, reply["desc"]!["updateItemList"]!.AsArray().Count);
            Assert.Null(reply["desc"]!["attachList"]);
            var saved = (await accounts.LoadGameAccountAsync(session.Binding))!;
            Assert.Equal(dust.Quantity - 1000, Item(saved, 304).Quantity);
            Assert.Equal(Balance(state, "gcoin") - 400000, Balance(saved, "gcoin"));
            Assert.Equal(blessing.Quantity - 3, Item(saved, blessing.ItemId).Quantity);
            Assert.Equal(1, Item(saved, 31000108).Quantity); // mounted result isn't credited to the bag
            Assert.Empty(rolls);
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public async Task ComposeDistinguishesBagAndMountedCostsAndRollsBackOnReceiptFailure()
    {
        var path = TestPath();
        try
        {
            await DevelopmentScenarios.CreateAsync(path, Content, uru: true);
            var rolls = new Queue<int>([999999, 0, 999999, 0, 999999, 0, 999999]);
            await using var server = new Server(path, _ => rolls.Dequeue());
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            var session = await accounts.OpenSelectedGameSessionAsync();
            var current = server.Services.GetRequiredService<UruContent>();
            var weights = server.Services.GetRequiredService<UruComposeContent>();
            Assert.Equal("historical-compatibility", weights.Mode);
            Assert.Equal("12.2.0", weights.WeightSourceVersion);
            Assert.Equal("12.4.1", current.SourceVersion);
            var state = (await accounts.LoadGameAccountAsync(session.Binding))!;
            var source = Item(state, 30000504); // 50/50 in the acknowledged historical configuration.
            var ordinary = await Send(client, session, $"AutoComposeUru?isn={source.InstanceId}&count=1&cKey=bag-compose");
            Assert.Equal(2, (int)ordinary["desc"]!["materialItemList"]![0]!["qty"]!);
            Assert.Equal(30000505, (int)ordinary["desc"]!["attachList"]![0]!["value"]!);
            var batch = await Send(client, session, "BatchComposeUru?grade=4&count=2&cKey=batch");
            Assert.Equal(4, batch["desc"]!["materialItemList"]!.AsArray().Sum(x => (int)x!["qty"]!));
            Assert.Equal(2, batch["desc"]!["attachList"]!.AsArray().Sum(x => (int)x!["qty"]!));
            await Send(client, session,
                $"EquipUru?heroGroupID=1&equipType=1&slotNo=0&isn={source.InstanceId}&cKey=wear");
            var before = (await accounts.LoadGameAccountAsync(session.Binding))!;
            const string mounted = "ComposeEquipUru?heroGroupID=1&equipType=1&slotNo=0&count=10&cKey=mounted";
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fixture_failure BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture failure'); END");
            await Send(client, session, mounted, status: HttpStatusCode.BadRequest);
            var rolledBack = (await accounts.LoadGameAccountAsync(session.Binding))!;
            Assert.Equal(Item(before, source.ItemId).Quantity, Item(rolledBack, source.ItemId).Quantity);
            Assert.Equal(Balance(before, "gcoin"), Balance(rolledBack, "gcoin"));
            Assert.Equal(30000504, Equipped(rolledBack));
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_failure");
            var equipped = await Send(client, session, mounted);
            Assert.True((bool)equipped["desc"]!["success"]!);
            Assert.Equal(2, (int)equipped["desc"]!["materialItemList"]![0]!["qty"]!);
            Assert.Equal(30000505, (int)equipped["desc"]!["uru"]![0]!["id"]!);
            Assert.Equal(2, equipped["desc"]!["attachList"]!.AsArray().Count);
            Assert.Equal(Balance(before, "gcoin") - 34_000, (long)equipped["desc"]!["ugi"]!["gcoin"]!);
            Assert.True(JsonNode.DeepEquals(equipped, await Send(client, session, mounted)));
            Assert.Empty(rolls);
            var other = await accounts.CreateAsync("Uru second account");
            await accounts.SelectAsync(other);
            var isolated = await accounts.OpenSelectedGameSessionAsync();
            await Send(client, isolated, mounted, expected: 1);
            Assert.Equal(0, Equipped((await accounts.LoadGameAccountAsync(isolated.Binding))!));
        }
        finally { Cleanup(path); }
    }

    private static string TestPath() => Path.Combine(Path.GetTempPath(), "mff-uru", Guid.NewGuid().ToString("N"));
    private static void Cleanup(string path)
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }
    private static int Equipped(Account account) => (int)account.Characters.Select(x => JsonNode.Parse(x.DetailsJson)!)
        .Single(x => (int?)x["gid"] == 1)["equipments"]![0]!["uru"]![0]!["id"]!;
    private static AccountItem Item(Account account, int id) => account.Items.Single(x => x.ItemId == id);
    private static long Balance(Account account, string resource) => account.Balances.Single(x => x.Resource == resource).Amount;
    private static string Encode(string value) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(value)));

    private static async Task<JsonObject> Send(HttpClient client, GameSession session, string request, int expected = 0,
        bool compressed = false, HttpStatusCode status = HttpStatusCode.OK)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(request, session.PacketKey, session.Binding.Token)), "bin", "packet.bin");
        using var response = await client.PostAsync("/NM/FF", form);
        Assert.Equal(status, response.StatusCode);
        if (status != HttpStatusCode.OK) return new JsonObject();
        var result = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), session.PacketKey, compressed))!.AsObject();
        Assert.True((int)result["err"]! == expected, $"{request.Split('?')[0]}: {result}");
        return result;
    }

    private sealed class Server(string path, Func<int, int> draw) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", path)
            .ConfigureServices(services =>
            {
                services.RemoveAll<UruService>();
                services.AddSingleton(s => new UruService(s.GetRequiredService<IHeroGrowthAccountStore>(),
                    s.GetRequiredService<UruContent>(), s.GetRequiredService<EquipmentContent>(),
                    s.GetRequiredService<UruComposeContent>(), draw));
            });
    }
}
