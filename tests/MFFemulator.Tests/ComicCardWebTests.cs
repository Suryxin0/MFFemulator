using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.DevTools;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed class ComicCardWebTests
{
    private static readonly string Content = Path.Combine(AppContext.BaseDirectory, "content", "12.4.1");

    [Fact]
    public void TargetCatalogHasAllBaseAndAwakenedCardIdentities()
    {
        var data = ComicCardContent.Load(Path.Combine(Content, "comic-card-content.json.gz"),
            ItemIndexContent.Load(Path.Combine(Content, "item-index.json.gz")));
        Assert.Equal(882, data.Items.Count);
        Assert.Equal(124, data.Groups.Count);
        Assert.Equal(5208, data.Qualities.Values.Sum(x => x.Length));
        Assert.Equal(31290, data.Options.Count);
        Assert.Equal(35, data.Books.Count);
        Assert.Equal(23, data.Contents.Count);
        Assert.Equal(43, data.Contents.Values.Sum(x => x.Length));
        Assert.Equal(1000, data.SecondDeckCost);
        Assert.Equal(Enumerable.Range(1, 6), data.ReawakenTickets.Values.Order());
        Assert.Equal(13, data.Conversions.Length);
        Assert.Contains(data.Conversions, x => x is { Premium: false, Grade: 6, ItemId: 9266, Cost: 9500 });
        Assert.Contains(data.Conversions, x => x is { Premium: true, Grade: 6, ItemId: 9841, Cost: 10000 });
    }

    [Fact]
    public async Task EquipReplaceSelectAndRemovePersistWithoutRebilling()
    {
        using var fixture = await Fixture.Create();
        GameSession session;
        JsonObject removed;
        string request;
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Accounts(server);
            session = await accounts.OpenSelectedGameSessionAsync();
            var before = await Read(accounts, session);
            var first = before.Items.First(x => x.ItemId == 300000021);
            var replacement = before.Items.First(x => x.ItemId == 300000031);
            var second = before.Items.First(x => x.ItemId == 300000041);
            await Send(http, session, $"EquipCard?isn={first.InstanceId}&slotNo=0&deckNo=1&cKey=first");
            await Send(http, session, $"EquipCard?isn={replacement.InstanceId}&slotNo=0&deckNo=1&cKey=replace");
            var open = await Send(http, session, "UnlockCardDeck?deckNo=2&cKey=unlock");
            Assert.Equal(9000, (long)open["desc"]!["ugi"]!["gcashFree"]!);
            await Send(http, session, $"EquipCard?isn={second.InstanceId}&slotNo=1&deckNo=2&cKey=second");
            var mode = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes("11-2")));
            await Send(http, session, $"SaveCardContents?cardContents={mode}&cKey=mode");
            var state = await Read(accounts, session);
            Assert.Equal(0, Wear(state, first.InstanceId));
            Assert.Equal(1, Wear(state, replacement.InstanceId));
            Assert.Equal(1, Wear(state, second.InstanceId));
            request = $"UnequipCard?isn={second.InstanceId}&slotNo=1&deckNo=2&cKey=remove";
            removed = await Send(http, session, request);
            Assert.Equal(8700, (long)removed["desc"]!["ugi"]!["gcashFree"]!); // quality 3, not one star
        }
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            Assert.True(JsonNode.DeepEquals(removed, await Send(http, session, request)));
            var accounts = Accounts(server);
            var after = await Read(accounts, await accounts.OpenSelectedGameSessionAsync());
            var projections = server.Services.GetRequiredService<AccountResponses>();
            var profile = projections.Project("Login", after, 0)["desc"]!["accountInfo"]!;
            Assert.Equal(1, (int)profile["numCardDecksPurchased"]!);
            Assert.True((long)profile["cardDeck"]!["1"]![0]! > 0);
            Assert.Equal(0, (long)profile["cardDeck"]!["2"]![1]!);
            Assert.Equal(2, (int)projections.Project("Login2", after, 0)["desc"]!["cardContents"]!["11"]!);
        }
    }

    [Fact]
    public async Task CardBookOwnershipIsDerivedThenSavedWithoutTouchingAnotherAccount()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Accounts(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var data = server.Services.GetRequiredService<ComicCardContent>();
        var group = data.Books.Keys.Min();
        var projection = server.Services.GetRequiredService<AccountResponses>();
        var before = await Read(accounts, session);
        Assert.DoesNotContain(before.Progress, p => p.Name == ComicCardService.CollectionField);
        var displayed = projection.Project("Login", before, 0)["desc"]!["CCInfo"]!;
        Assert.Equal(data.Books[group].Items.Length, displayed["CList"]!.ToString().Split(',').Length);
        Assert.DoesNotContain((await Read(accounts, session)).Progress, p => p.Name == ComicCardService.CollectionField);
        var request = $"CardBookComplete?cardBookGroupID={group}&cKey=book";
        var completed = await Send(http, session, request);
        Assert.Equal(group.ToString(), (string)completed["desc"]!["CBList"]!);
        Assert.True(JsonNode.DeepEquals(completed, await Send(http, session, request)));
        Assert.Equal(group.ToString(), (string)projection.Project("Login", await Read(accounts, session), 0)
            ["desc"]!["CCInfo"]!["CBList"]!);
        var another = await accounts.CreateAsync("Card isolation");
        await accounts.SelectAsync(another);
        var other = await accounts.OpenSelectedGameSessionAsync();
        await Send(http, other, request, error: 1);
        Assert.DoesNotContain((await Read(accounts, other)).Progress, p => p.Name == ComicCardService.CollectionField);
    }

    [Fact]
    public async Task CardMaterialConversionUsesBothTargetPoolsAndIsIdempotent()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var data = server.Services.GetRequiredService<ComicCardContent>();
        var accounts = Accounts(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var premiumSerial = (await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
        {
            const int premiumCard = 300000306;
            var item = InventoryChanges.Add(account, premiumCard, ComicCardService.ItemType, 1, 1).Single();
            var details = JsonNode.Parse(item.DetailsJson)!.AsObject();
            details["enLv"] = 4;
            details["opt"] = data.FixtureOptions(premiumCard, 4);
            item.DetailsJson = details.ToJsonString();
            return new() { ["isn"] = item.InstanceId };
        }))!["isn"]!.GetValue<long>();
        var before = await Read(accounts, session);
        var ordinary = before.Items.Where(x => x.ItemId == 300000021).Take(2).Select(x => x.InstanceId).ToArray();
        Assert.Equal(2, ordinary.Length);
        var serials = ordinary.Append(premiumSerial).ToArray();
        var encoded = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(string.Join(',', serials))));
        var request = $"ConvertItem?materialISN={encoded}&cKey=card-to-material";
        var reply = await Send(http, session, request);
        Assert.True(JsonNode.DeepEquals(reply, await Send(http, session, request)));
        Assert.Equal(before.Balances.Single(x => x.Resource == "gcoin").Amount - 16500, (long)reply["desc"]!["coin"]!);
        var rewards = reply["desc"]!["attachedItemList"]!.AsArray();
        Assert.Equal(2, (int)rewards.Single(x => (int?)x?["value"] == 9261)!["qty"]!);
        Assert.Equal(1, (int)rewards.Single(x => (int?)x?["value"] == 9841)!["qty"]!);
        var after = await Read(accounts, session);
        Assert.DoesNotContain(after.Items, x => serials.Contains(x.InstanceId));
        Assert.Contains(after.Items, x => x.ItemId == 9261 && x.ItemType == 130 && x.Quantity >= 2);
        Assert.Contains(after.Items, x => x.ItemId == 9841 && x.ItemType == 139 && x.Quantity >= 1);
    }

    [Fact]
    public async Task BatchSaleAndWearRollbackAndKeepUnknownFields()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Accounts(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var before = await Read(accounts, session);
        var cards = before.Items.Where(x => x.ItemId == 300000021).ToArray();
        var sold = cards[0].InstanceId;
        var equipped = cards[1].InstanceId;
        var next = before.Items.First(x => x.ItemId == 300000031).InstanceId;
        await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
        {
            var item = account.Items.Single(x => x.InstanceId == equipped);
            var detail = JsonNode.Parse(item.DetailsJson)!.AsObject();
            detail["future"] = new JsonObject { ["number"] = 42 };
            item.DetailsJson = detail.ToJsonString();
            return new();
        });
        await Send(http, session, $"ItemLockAndUnLock?isn={equipped}&ltype=1&cKey=lock");
        await Send(http, session, $"EquipCard?isn={equipped}&slotNo=0&deckNo=1&cKey=equip");
        var values = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes($"{sold}:1,{next}:1")));
        var sale = $"SellSeveralItems?isnList={values}&cKey=sale";
        var context = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
        await using (var db = await context.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER card_test_failure BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'card test'); END");
        await Send(http, session, sale, status: HttpStatusCode.BadRequest);
        Assert.Contains((await Read(accounts, session)).Items, i => i.InstanceId == sold);
        await using (var db = await context.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER card_test_failure");
        var receipt = await Send(http, session, sale);
        Assert.Equal(2, receipt["desc"]!["success"]!.AsArray().Count);
        Assert.True(JsonNode.DeepEquals(receipt, await Send(http, session, sale)));
        var after = await Read(accounts, session);
        Assert.DoesNotContain(after.Items, x => x.InstanceId == sold || x.InstanceId == next);
        var unknown = JsonNode.Parse(after.Items.Single(x => x.InstanceId == equipped).DetailsJson)!;
        Assert.Equal(42, (int)unknown["future"]!["number"]!);
        Assert.Equal(1, (int)unknown["lockYN"]!);
        Assert.Equal(1, (int)unknown["wear"]!);
    }

    [Fact]
    public async Task ManualQuickAndMultiResultBatchPreserveInstancesAndSpendMaterialsOnce()
    {
        using var fixture = await Fixture.Create();
        GameSession session;
        long batchTarget;
        string batchRequest;
        JsonObject batchReceipt;
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Accounts(server);
            session = await accounts.OpenSelectedGameSessionAsync();
            var data = server.Services.GetRequiredService<ComicCardContent>();
            var ids = (await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                var manual = AddCard(account, data, 300000021);
                var quick = AddCard(account, data, 300000022);
                var quickStack = InventoryChanges.Add(account, 9262, 130, 999, 5).Single();
                var batch = AddCard(account, data, 300000023);
                AddCard(account, data, 300000033);
                var locked = AddCard(account, data, 300000043, true);
                var first = InventoryChanges.Add(account, 9261, 130, 1, 5).Select(x => x.InstanceId).ToArray();
                var batchStack = InventoryChanges.Add(account, 9263, 130, 999, 10).Single();
                return new() { ["manual"] = manual.InstanceId, ["quick"] = quick.InstanceId, ["batch"] = batch.InstanceId,
                    ["locked"] = locked.InstanceId, ["manualMaterials"] = Encode(first), ["stack"] = batchStack.InstanceId,
                    ["quickStack"] = quickStack.InstanceId };
            }))!;
            var manual = (long)ids["manual"]!;
            var quick = (long)ids["quick"]!;
            batchTarget = (long)ids["batch"]!;
            var gold = (await Read(accounts, session)).Balances.Single(x => x.Resource == "gcoin").Amount;
            var request = $"CardUpgrade?isn={manual}&materialISN={ids["manualMaterials"]}&cKey=manual";
            var manualReceipt = await Send(http, session, request);
            Assert.Equal(300000022, (int)manualReceipt["desc"]!["id"]!);
            Assert.Equal(manual, (long)manualReceipt["desc"]!["isn"]!);
            Assert.Equal(5, manualReceipt["desc"]!["updateItemList"]!.AsArray().Count);
            Assert.True(JsonNode.DeepEquals(manualReceipt, await Send(http, session, request)));
            var quickReceipt = await Send(http, session, $"CardQuickUpgrade?isn={quick}&cKey=quick");
            Assert.Equal(300000023, (int)quickReceipt["desc"]!["id"]!);
            var quickDelta = Assert.Single(quickReceipt["desc"]!["updateItemList"]!.AsArray());
            Assert.Equal((long)ids["quickStack"]!, (long)quickDelta!["isn"]!);
            Assert.Equal(0, (long)quickDelta["qty"]!);
            batchRequest = "CardBatchUpgrade?grade=3&cKey=batch";
            batchReceipt = await Send(http, session, batchRequest);
            var desc = batchReceipt["desc"]!;
            Assert.Equal(2, desc["upCard"]!.AsArray().Count);
            Assert.All(desc["upCard"]!.AsArray(), row => Assert.InRange((int)row!["quality"]!, 1, 6));
            Assert.Contains(desc["updateItemList"]!.AsArray(), row => (long?)row!["isn"] == (long)ids["stack"]! && (long?)row["qty"] == 0);
            var migrated = await Read(accounts, session);
            Assert.Contains(migrated.Items, x => x.InstanceId == (long)ids["locked"]! && x.ItemId == 300000043);
            Assert.DoesNotContain(migrated.Items, x => x.InstanceId == (long)ids["stack"]!);
            Assert.Equal(gold - 8_000 - 13_000 - 22_000 * desc["upCard"]!.AsArray().Count, (long)desc["coin"]!);
        }
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            Assert.True(JsonNode.DeepEquals(batchReceipt, await Send(http, session, batchRequest)));
            var accounts = Accounts(server);
            var after = await Read(accounts, await accounts.OpenSelectedGameSessionAsync());
            Assert.Contains(after.Items, x => x.InstanceId == batchTarget && x.ItemId == 300000024);
        }
    }

    [Fact]
    public async Task EquippedCardCraftingAndQualityConversionPreserveSlotAndRollbackReceiptFailure()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Accounts(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var data = server.Services.GetRequiredService<ComicCardContent>();
        var ids = (await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
        {
            var target = AddCard(account, data, 300000306, true);
            var normal = InventoryChanges.Add(account, 9266, 130, 999, 30).Single();
            var premium = InventoryChanges.Add(account, 9841, 139, 999, 4).Single();
            var cube = InventoryChanges.Add(account, data.CoreItem, 127, 999, 20_000).Single();
            return new() { ["target"] = target.InstanceId, ["normal"] = normal.InstanceId, ["premium"] = premium.InstanceId,
                ["initialCubes"] = cube.Quantity };
        }))!;
        var serial = (long)ids["target"]!;
        var normalMaterial = (long)ids["normal"]!;
        var premiumMaterial = (long)ids["premium"]!;
        await Send(http, session, $"EquipCard?isn={serial}&slotNo=0&deckNo=1&cKey=craft-equip");
        var materials = Encode(Enumerable.Repeat(normalMaterial, 5));
        string[] colors = [];
        for (var n = 1; n <= 6; n++)
        {
            var reply = await Send(http, session, $"AwakenCard?isn={serial}&materialISN={materials}&cKey=craft-{n}");
            var desc = reply["desc"]!;
            Assert.Equal(data.Items.Values.Single(x => x.Group == 1030 && x.Grade == 6 + n).Id, (int)desc["id"]!);
            Assert.Equal(n, desc["awakenOptionData"]!.ToString().Split(',').Length);
            var updatedColors = desc["awakenColor"]!.ToString().Split(',');
            Assert.Equal(colors, updatedColors.Take(n - 1));
            Assert.Contains(updatedColors[^1], new[] { "1", "2", "3" });
            colors = updatedColors;
            if (n == 1)
            {
                var partial = await Send(http, session,
                    $"ConvertAwakenQuality?isn={serial}&materialISN={premiumMaterial}&fixOption=&cKey=partial");
                Assert.Equal((int)desc["id"]!, (int)partial["desc"]!["id"]!);
                colors = partial["desc"]!["awakenColor"]!.ToString().Split(',');
                Assert.Single(colors);
            }
        }
        var convert = await Send(http, session, $"ConvertQuality?isn={serial}&materialISN={Encode([premiumMaterial])}&cKey=quality");
        var converted = convert["desc"]!;
        Assert.Equal(string.Join(',', colors), (string)converted["awakenColor"]!);
        var options = converted["awakenOptionData"]!.ToString().Split(',');
        var fixedSlots = Encode([1, 2, 3, 4, 5]);
        var request = $"ConvertAwakenQuality?isn={serial}&materialISN={premiumMaterial}&fixOption={fixedSlots}&cKey=fixed";
        var before = await Read(accounts, session);
        var context = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
        await using (var db = await context.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER craft_test_failure BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'craft test'); END");
        await Send(http, session, request, status: HttpStatusCode.BadRequest);
        var rollback = await Read(accounts, session);
        Assert.Equal(before.Items.Single(x => x.InstanceId == serial).DetailsJson, rollback.Items.Single(x => x.InstanceId == serial).DetailsJson);
        Assert.Equal(before.Items.Single(x => x.InstanceId == premiumMaterial).Quantity, rollback.Items.Single(x => x.InstanceId == premiumMaterial).Quantity);
        Assert.Equal(before.Items.Single(x => x.ItemId == data.CoreItem).Quantity, rollback.Items.Single(x => x.ItemId == data.CoreItem).Quantity);
        Assert.Equal(before.Balances.Single(x => x.Resource == "gcashFree").Amount, rollback.Balances.Single(x => x.Resource == "gcashFree").Amount);
        await using (var db = await context.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER craft_test_failure");
        var fixedReply = await Send(http, session, request);
        var fixedDesc = fixedReply["desc"]!;
        Assert.Equal(options.Take(5), fixedDesc["awakenOptionData"]!.ToString().Split(',').Take(5));
        Assert.Equal(colors.Take(5), fixedDesc["awakenColor"]!.ToString().Split(',').Take(5));
        Assert.Equal(9500, (long)fixedDesc["ugi"]!["gcashFree"]!);
        Assert.True(JsonNode.DeepEquals(fixedReply, await Send(http, session, request)));
        var noLockReply = await Send(http, session,
            $"ConvertAwakenQuality?isn={serial}&materialISN={premiumMaterial}&fixOption=&cKey=unfixed");
        Assert.Equal((long)fixedDesc["coin"]! - 100_000, (long)noLockReply["desc"]!["coin"]!);
        var beforeTicket = await Read(accounts, session);
        var ticket = beforeTicket.Items.Single(x => x.ItemId == data.ReawakenTickets.Single(t => t.Value == 1).Key);
        var previousColors = noLockReply["desc"]!["awakenColor"]!.ToString().Split(',');
        var selected = previousColors[0] == "1" ? 2 : 1;
        var ticketRequest = $"UseItem?itemType=346&isn={ticket.InstanceId}&cardIsn={serial}&awakenColor={selected}&cKey=card-ticket";
        var ticketReply = await Send(http, session, ticketRequest);
        Assert.True(JsonNode.DeepEquals(ticketReply, await Send(http, session, ticketRequest)));
        var ticketDesc = ticketReply["desc"]!;
        previousColors[0] = selected.ToString();
        Assert.Equal(string.Join(',', previousColors), (string)ticketDesc["awakenColor"]!);
        Assert.Equal((int)converted["quality"]!, (int)ticketDesc["quality"]!);
        Assert.Equal(ticket.Quantity - 1, (long)ticketDesc["updateItemList"]![0]!["qty"]!);
        var after = await Read(accounts, session);
        var item = after.Items.Single(x => x.InstanceId == serial);
        Assert.Equal(320000306, item.ItemId);
        Assert.Equal((string)converted["option"]!, (string)JsonNode.Parse(item.DetailsJson)!["opt"]!);
        Assert.Equal(beforeTicket.Balances.Single(x => x.Resource == "gcoin").Amount,
            after.Balances.Single(x => x.Resource == "gcoin").Amount);
        Assert.Equal(1, Wear(after, serial));
        Assert.Equal(1, (int)JsonNode.Parse(item.DetailsJson)!["lockYN"]!);
        Assert.Equal(serial, (long)JsonNode.Parse(after.Progress.Single(x => x.Name == "accountInfo").ValueJson)!["cardDeck"]!["1"]![0]!);
        Assert.Equal((long)ids["initialCubes"]! - 10_200 - 2_250, after.Items.Single(x => x.ItemId == data.CoreItem).Quantity);
    }

    private static AccountItem AddCard(Account account, ComicCardContent data, int id, bool locked = false)
    {
        var card = InventoryChanges.Add(account, id, ComicCardService.ItemType, 1, 1).Single();
        var fields = JsonNode.Parse(card.DetailsJson)!.AsObject();
        fields["enLv"] = 4;
        fields["opt"] = data.FixtureOptions(id, 4);
        fields["lockYN"] = locked ? 1 : 0;
        card.DetailsJson = fields.ToJsonString();
        return card;
    }

    private static string Encode(IEnumerable<long> values) =>
        Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(string.Join(',', values))));

    private static AccountAdministration Accounts(WebApplicationFactory<Program> server) =>
        server.Services.GetRequiredService<AccountAdministration>();
    private static async Task<Account> Read(AccountAdministration accounts, GameSession session) =>
        (await accounts.LoadGameAccountAsync(session.Binding))!;
    private static int Wear(Account account, long serial) =>
        (int)JsonNode.Parse(account.Items.Single(x => x.InstanceId == serial).DetailsJson)!["wear"]!;
    private static async Task<JsonObject> Send(HttpClient client, GameSession session, string request, int error = 0,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(request, session.PacketKey, session.Binding.Token)), "bin", "packet.bin");
        using var response = await client.PostAsync("/NM/FF", form);
        Assert.Equal(status, response.StatusCode);
        if (status != HttpStatusCode.OK) return new();
        var result = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), session.PacketKey, false))!.AsObject();
        Assert.True((int)result["err"]! == error, $"{request.Split('?')[0]}: {result}");
        return result;
    }

    private sealed class Fixture : IDisposable
    {
        private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mff-comic-card"));
        private string Folder { get; } = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        public static async Task<Fixture> Create()
        {
            var fixture = new Fixture();
            try { await DevelopmentScenarios.CreateAsync(fixture.Folder, Content, comicCards: true); return fixture; }
            catch { fixture.Dispose(); throw; }
        }
        public WebApplicationFactory<Program> Start() => new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b => b.UseSetting("MFF:DataDirectory", Folder));
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Path.GetDirectoryName(Path.GetFullPath(Folder)) == Root && Directory.Exists(Folder))
                Directory.Delete(Folder, true);
        }
    }
}
