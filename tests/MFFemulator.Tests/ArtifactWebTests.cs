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

public sealed class ArtifactWebTests
{
    private static readonly string Content = Path.Combine(AppContext.BaseDirectory, "content", "12.4.1");

    [Fact]
    public void HistoricalWeightsRejectChangedTargetCandidates()
    {
        var index = ItemIndexContent.Load(Path.Combine(Content, "item-index.json.gz"));
        var current = ArtifactContent.Load(Path.Combine(Content, "artifact-content.json"), index);
        var path = Path.Combine(Content, "artifact-primary-weights.json");
        Assert.Equal("12.2.0", ArtifactPrimaryWeights.Load(path, current).WeightSourceVersion);
        var altered = current.Items.ToDictionary();
        var item = altered[501000001];
        altered[item.Id] = item with { Primary = item.Primary.Where(x => x.Key != 127).ToDictionary() };
        Assert.Throws<InvalidDataException>(() => ArtifactPrimaryWeights.Load(path, current with { Items = altered }));
    }

    [Fact]
    public async Task EquipSameGroupAndRemoveKeepOneInstanceAndReplayAfterRestart()
    {
        using var fixture = await Fixture.Create();
        GameSession session;
        JsonObject removed;
        long recoveredSerial;
        const string remove = "UnequipArtifact?heroGroupID=1&equipType=8&cKey=remove";
        await using (var server = new Server(fixture.Path, _ => throw new InvalidOperationException("Same group rolls no dice")))
        {
            using var client = server.CreateClient();
            var accounts = Accounts(server);
            session = await accounts.OpenSelectedGameSessionAsync();
            var before = await Load(accounts, session);
            var first = Item(before, 505000101, 5);
            var next = Item(before, 506000101, 4);
            await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                var row = account.Items.Single(x => x.InstanceId == next.InstanceId);
                var value = Details(row); value["futureField"] = new JsonObject { ["keep"] = true };
                row.DetailsJson = value.ToJsonString();
                return new JsonObject();
            });
            var mounted = (await Send(client, session, Wear(first, "first")))["desc"]!["equip"]!;
            Assert.Equal(75000, (int)mounted["ep"]!);
            mounted = (await Send(client, session, Wear(next, "same")))["desc"]!["equip"]!;
            Assert.Equal(5, (int)mounted["enLv"]!);
            Assert.Equal(0, (int)mounted["ep"]!);
            Assert.Equal("0-127-" + server.Services.GetRequiredService<ArtifactContent>().GradeLevels[6][5],
                Option(mounted).Split(',')[0]);
            Assert.True((bool)mounted["futureField"]!["keep"]!);
            var worn = await Load(accounts, session);
            Assert.DoesNotContain(worn.Items, x => x.InstanceId == first.InstanceId || x.InstanceId == next.InstanceId);
            Assert.Equal(506000101, (int)Equipped(worn)!["id"]!);
            Assert.True(JsonNode.DeepEquals(OrdinaryGear(before), OrdinaryGear(worn)));
            removed = await Send(client, session, remove);
            var restored = removed["desc"]!["updateItemList"]![0]!;
            recoveredSerial = (long)restored["isn"]!;
            Assert.True(recoveredSerial > before.Items.Max(x => x.InstanceId));
            Assert.True((bool)restored["futureField"]!["keep"]!);
            Assert.Equal(9200, (int)removed["desc"]!["ugi"]!["gcashFree"]!);
        }
        await using (var server = new Server(fixture.Path, _ => 0))
        {
            using var client = server.CreateClient();
            Assert.True(JsonNode.DeepEquals(removed, await Send(client, session, remove)));
            var accounts = Accounts(server);
            var saved = await Load(accounts, await accounts.OpenSelectedGameSessionAsync());
            Assert.Null(Equipped(saved));
            Assert.Equal(9200, Balance(saved, "gcashFree"));
            Assert.Single(saved.Items, x => x.InstanceId == recoveredSerial);
        }
    }

    [Theory]
    [InlineData(0, 5, 0)]
    [InlineData(450000, 4, 100000)]
    [InlineData(950000, 2, 0)]
    public async Task CrossGroupLowerReplacementUsesTheActualRoll(int roll, int level, int progress)
    {
        using var fixture = await Fixture.Create();
        var calls = 0;
        await using var server = new Server(fixture.Path, scale =>
        {
            Assert.Equal(1_000_000, scale);
            calls++;
            return roll;
        });
        using var client = server.CreateClient();
        var accounts = Accounts(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var before = await Load(accounts, session);
        // Replace a Captain artifact with a lower Hulk artifact on the same hero.
        // Transfer uses the artifacts' designated groups, not the wearer.
        var old = Item(before, 505000101, 5);
        var next = Item(before, 506000201, 4);
        await Send(client, session, Wear(old, "old"));
        var equip = (await Send(client, session, Wear(next, "new")))["desc"]!["equip"]!;
        Assert.Equal(level, (int)equip["enLv"]!);
        Assert.Equal(progress, (int)equip["ep"]!);
        Assert.Equal(1, calls);
        // Higher incoming level on this path is not transferred or randomized.
        var higher = before.Items.Last(x => x.ItemId == 505000101);
        equip = (await Send(client, session, Wear(higher, "higher")))["desc"]!["equip"]!;
        Assert.Equal(5, (int)equip["enLv"]!);
        Assert.Equal(75000, (int)equip["ep"]!);
        Assert.Equal(1, calls);
        var removed = (await Send(client, session,
            "UnequipArtifact?heroGroupID=1&equipType=8&cKey=return-nonzero"))["desc"]!["updateItemList"]![0]!;
        Assert.Equal(75000, (int)removed["enPt"]!);
        Assert.Equal(5, (int)removed["enLv"]!);
        Assert.True(JsonNode.DeepEquals(equip["opt"], removed["opt"]));
        var restored = (await Load(accounts, await accounts.OpenSelectedGameSessionAsync())).Items
            .Single(x => x.InstanceId == (long)removed["isn"]!);
        Assert.Equal(75000, (int)Details(restored)["enPt"]!);
    }

    [Fact]
    public async Task EnhanceAndRerollFromBagAndHeroOnlyConsumeSelectedMaterials()
    {
        using var fixture = await Fixture.Create();
        var draws = new Queue<(int Scale, int Roll)>([(1000000, 999999), (1000000, 999999),
            (1000000, 250000), (10000, 0), (1000000, 0), (1000000, 500000), (10000, 0)]);
        await using var server = new Server(fixture.Path, scale =>
        {
            var next = draws.Dequeue();
            Assert.Equal(next.Scale, scale);
            return next.Roll;
        });
        using var client = server.CreateClient();
        var accounts = Accounts(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var before = await Load(accounts, session);
        var artifact = Item(before, 506000101, 0);
        var material = Item(before, 506000201, 4);
        var dust = Item(before, 9501);
        var token = Item(before, 9903);
        var privateOption = Option(Details(artifact)).Split(',')[2];
        var fails = (await Send(client, session,
            $"EnchantArtifact?sourceISN={artifact.InstanceId}&mISN={dust.InstanceId}&mCount=1&heroGroupID=0&equipType=0&cKey=fail"))["desc"]!;
        Assert.Equal(0, (int)fails["isSuccess"]!);
        Assert.Equal(25000, (int)fails["updateItemList"]![1]!["enPt"]!);
        Assert.Equal(Balance(before, "gcoin") - 7500, (long)fails["coin"]!);
        var succeeds = (await Send(client, session,
            $"EnchantArtifact?sourceISN={artifact.InstanceId}&mISN={dust.InstanceId}&mCount=20&heroGroupID=0&equipType=0&cKey=success"))["desc"]!;
        Assert.Equal(1, (int)succeeds["isSuccess"]!);
        Assert.Equal(1, (int)succeeds["updateItemList"]![1]!["enLv"]!);
        Assert.Equal(0, (int)succeeds["updateItemList"]![1]!["enPt"]!);
        await Send(client, session, $"ItemLockAndUnLock?isn={material.InstanceId}&ltype=1&cKey=lock");
        var changed = (await Send(client, session,
            $"ChangeArtifactOption?sourceISN={artifact.InstanceId}&materialISN={material.InstanceId}&heroGroupID=0&equipYN=0&cKey=wash"))["desc"]!;
        Assert.Null(changed["equip"]);
        Assert.Equal(0, (int)changed["updateItemList"]![1]!["qty"]!);
        Assert.StartsWith("0-129-", Option(changed["updateItemList"]![0]!));
        Assert.EndsWith("," + privateOption, Option(changed["updateItemList"]![0]!));
        await Send(client, session, Wear(artifact, "mount"));
        var enhanced = (await Send(client, session,
            $"EnchantArtifact?sourceISN=0&mISN={dust.InstanceId}&mCount=2&heroGroupID=1&equipType=8&cKey=hero-up"))["desc"]!;
        Assert.Equal(2, (int)enhanced["equip"]!["enLv"]!);
        Assert.Single(enhanced["updateItemList"]!.AsArray());
        changed = (await Send(client, session,
            $"ChangeArtifactOption?sourceISN=0&materialISN={token.InstanceId}&heroGroupID=1&equipYN=1&cKey=hero-wash"))["desc"]!;
        Assert.Single(changed["updateItemList"]!.AsArray());
        Assert.StartsWith("0-131-", Option(changed["equip"]!));
        Assert.EndsWith("," + privateOption, Option(changed["equip"]!));
        var after = await Load(accounts, session);
        Assert.Equal(dust.Quantity - 23, Item(after, 9501).Quantity);
        Assert.Equal(token.Quantity - 1, Item(after, 9903).Quantity);
        Assert.DoesNotContain(after.Items, x => x.InstanceId == material.InstanceId || x.InstanceId == artifact.InstanceId);
        Assert.Equal(Balance(before, "gcoin") - 7500 - 150000 - 14000 - 200000, Balance(after, "gcoin"));
        Assert.Empty(draws);
    }

    [Fact]
    public async Task BatchOperationsRollbackAndAreIsolatedByAccount()
    {
        using var fixture = await Fixture.Create();
        await using var server = new Server(fixture.Path, _ => 0);
        using var client = server.CreateClient();
        var accounts = Accounts(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var before = await Load(accounts, session);
        var one = Item(before, 501000001); var two = Item(before, 502000001);
        var three = Item(before, 503000001); var four = Item(before, 504000101);
        var six = Item(before, 506000101, 0);
        var disassemble = $"DisassembleArtifact?isnList={Encode($"{one.InstanceId},{two.InstanceId}")}&cKey=dis";
        var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fixture_failure BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture failure'); END");
        await Send(client, session, disassemble, status: HttpStatusCode.BadRequest);
        var original = await Load(accounts, session);
        Assert.Equal(Balance(before, "gcoin"), Balance(original, "gcoin"));
        Assert.Equal(Item(before, 9501).Quantity, Item(original, 9501).Quantity);
        Assert.Contains(original.Items, x => x.InstanceId == one.InstanceId);
        Assert.Contains(original.Items, x => x.InstanceId == two.InstanceId);
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_failure");
        var first = await Send(client, session, disassemble);
        Assert.True(JsonNode.DeepEquals(first, await Send(client, session, disassemble)));
        Assert.Equal(Item(before, 9501).Quantity + 20, (long)first["desc"]!["updateItemList"]![2]!["qty"]!);
        var converted = (await Send(client, session,
            $"ConvertItem?materialISN={Encode($"{four.InstanceId},{six.InstanceId}")}&cKey=convert"))["desc"]!;
        Assert.Equal(new[] { 9901, 9903 }, converted["attachedItemList"]!.AsArray().Select(x => (int)x!["value"]!));
        Assert.Equal(2, converted["updateItemList"]!.AsArray().Count);
        var sellAlso = before.Items.Last(x => x.ItemId == 503000001);
        await Send(client, session, $"ItemLockAndUnLock?isn={three.InstanceId}&ltype=1&cKey=lock");
        await Send(client, session, $"ItemLockAndUnLock?isn={three.InstanceId}&ltype=0&cKey=unlock");
        var sold = (await Send(client, session,
            $"SellSeveralItems?isnList={Encode($"{three.InstanceId}:1,{sellAlso.InstanceId}:1")}&cKey=sell"))["desc"]!;
        Assert.Equal(2, sold["success"]!.AsArray().Count);
        var after = await Load(accounts, session);
        Assert.Equal(Balance(before, "gcoin") - 5625 - 20000 + 60, Balance(after, "gcoin"));
        Assert.Equal(Item(before, 9901).Quantity + 1, Item(after, 9901).Quantity);
        Assert.Equal(Item(before, 9903).Quantity + 1, Item(after, 9903).Quantity);
        var other = await accounts.CreateAsync("Artifact second account");
        await accounts.SelectAsync(other);
        var isolated = await accounts.OpenSelectedGameSessionAsync();
        await Send(client, isolated, disassemble, expected: 1);
        Assert.Null(Equipped(await Load(accounts, isolated)));
    }

    private static AccountAdministration Accounts(Server server) => server.Services.GetRequiredService<AccountAdministration>();
    private static async Task<Account> Load(AccountAdministration accounts, GameSession session) =>
        (await accounts.LoadGameAccountAsync(session.Binding))!;
    private static AccountItem Item(Account account, int id, int? level = null) =>
        account.Items.First(x => x.ItemId == id && (level is null || (int?)Details(x)["enLv"] == level));
    private static JsonObject Details(AccountItem item) => JsonNode.Parse(item.DetailsJson)!.AsObject();
    private static JsonArray Equipment(Account account) => account.Characters.Select(x => JsonNode.Parse(x.DetailsJson)!)
        .Single(x => (int?)x["gid"] == 1)["equipments"]!.AsArray();
    private static JsonNode? Equipped(Account account) => Equipment(account).SingleOrDefault(x => (int?)x!["type"] == 8);
    private static JsonArray OrdinaryGear(Account account) => new(Equipment(account).Where(x => (int?)x!["type"] != 8)
        .Select(x => x!.DeepClone()).ToArray());
    private static string Option(JsonNode value) => (string)value["opt"]!;
    private static long Balance(Account account, string name) => account.Balances.Single(x => x.Resource == name).Amount;
    private static string Encode(string value) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(value)));
    private static string Wear(AccountItem item, string key) =>
        $"UseItem?itemType=8&heroGroupID=1&slotNo=0&equipType=8&isn={item.InstanceId}&cKey={key}";

    private static async Task<JsonObject> Send(HttpClient client, GameSession session, string request, int expected = 0,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(request, session.PacketKey, session.Binding.Token)), "bin", "packet.bin");
        using var response = await client.PostAsync("/NM/FF", form);
        Assert.Equal(status, response.StatusCode);
        if (status != HttpStatusCode.OK) return new JsonObject();
        var result = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), session.PacketKey, false))!.AsObject();
        Assert.True((int)result["err"]! == expected, $"{request.Split('?')[0]}: {result}");
        return result;
    }

    private sealed class Server(string path, Func<int, int> draw) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", path)
            .ConfigureServices(services =>
            {
                services.RemoveAll<ArtifactService>();
                services.AddSingleton(s => new ArtifactService(s.GetRequiredService<IHeroGrowthAccountStore>(),
                    s.GetRequiredService<ArtifactContent>(), s.GetRequiredService<ItemIndexContent>(),
                    s.GetRequiredService<ArtifactPrimaryWeights>(), draw));
            });
    }

    private sealed class Fixture : IDisposable
    {
        private static readonly string Root = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mff-artifact"));
        public string Path { get; } = System.IO.Path.Combine(Root, Guid.NewGuid().ToString("N"));
        public static async Task<Fixture> Create()
        {
            var fixture = new Fixture();
            try { await DevelopmentScenarios.CreateAsync(fixture.Path, Content, artifact: true); return fixture; }
            catch { fixture.Dispose(); throw; }
        }
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)) == Root && Directory.Exists(Path))
                Directory.Delete(Path, true);
        }
    }
}
