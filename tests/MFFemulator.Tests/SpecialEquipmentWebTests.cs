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

public sealed class SpecialEquipmentWebTests
{
    private static readonly string Content = Path.Combine(AppContext.BaseDirectory, "content", "12.4.1");

    [Fact]
    public void CurrentContentIncludesNewFamilyAndWeights()
    {
        var data = SpecialEquipmentContent.Load(Path.Combine(Content, "special-equipment-content.json"),
            ItemIndexContent.Load(Path.Combine(Content, "item-index.json.gz")));
        Assert.Equal(291, data.Items.Count);
        Assert.Equal(380, data.Options.Count);
        Assert.Equal([6, 7, 8], data.Items.Values.Where(x => x.Group == 10017 && x.Grade >= 6).Select(x => x.Grade).Order());
        Assert.All(data.Options.Values, group => Assert.Equal(10000, group.Sum(x => x.Weight)));
        Assert.Equal(540205, data.TabStage);
        Assert.Equal(1000, data.SecondSlotCost);
        Assert.Equal(6, data.MaxOrdinaryGrade);
    }

    [Fact]
    public async Task DoubleSlotReplacementAndNewSerialSurviveRestartWithoutRebilling()
    {
        using var fixture = await Fixture.Create();
        GameSession session;
        JsonObject remove;
        const string unequip = "UnequipSpecialEquipment?heroGroupID=1&equipType=17&cKey=remove";
        await using (var server = new Host(fixture.Directory))
        {
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            session = await accounts.OpenSelectedGameSessionAsync();
            var before = await Load(accounts, session);
            var first = Get(before, 204010701);
            var second = Get(before, 409060000);
            var replacement = Get(before, 417060000);
            const string open = "UnlockSpecialEquipmentSlot?heroGroupID=1&openSlotNo=2&cKey=open";
            var opened = await Send(client, session, open);
            Assert.True(JsonNode.DeepEquals(opened, await Send(client, session, open)));
            Assert.Equal(9000, (long)opened["desc"]!["ugi"]!["gcashFree"]!);
            var preset = await Send(client, session, $"SaveSpecialEquipmentContentsInfo?heroGroupID=1&specialEquipContentsInfo={Encoded("1:0-1,2:1-0")}&cKey=preset");
            Assert.Equal(1, (int)preset["desc"]!["heroInfo"]!["specialEquipContentInfo"]!.AsArray().Single(r => (int?)r?["slotNo"] == 2)!["contentType"]![0]!);
            Assert.Equal(first, (long)(await Send(client, session, Equip(first, 7, "slot1")))["desc"]!["isn"]!);
            await Send(client, session, Equip(second, 17, "slot2"));
            await Send(client, session, Equip(replacement, 17, "replace"));
            var worn = await Load(accounts, session);
            Assert.Equal(204010701, (int?)Slot(worn, 7)?["id"]);
            Assert.Equal(417060000, (int?)Slot(worn, 17)?["id"]);
            Assert.DoesNotContain(worn.Items, x => x.InstanceId == first || x.InstanceId == second || x.InstanceId == replacement);
            remove = await Send(client, session, unequip);
            Assert.Equal(8400, (long)remove["desc"]!["ugi"]!["gcashFree"]!);
            var restored = remove["desc"]!["updateItemList"]![0]!;
            Assert.Equal(7, (int)restored["type"]!);
            Assert.True((long)restored["isn"]! > before.Items.Max(x => x.InstanceId));
        }
        await using (var server = new Host(fixture.Directory))
        {
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            Assert.True(JsonNode.DeepEquals(remove, await Send(client, session, unequip)));
            var saved = await Load(accounts, await accounts.OpenSelectedGameSessionAsync());
            Assert.Null(Slot(saved, 17));
            Assert.NotNull(Slot(saved, 7));
            var restored = (long)remove["desc"]!["updateItemList"]![0]!["isn"]!;
            await Send(client, session, Equip(restored, 17, "remount"));
            Assert.Equal(417060000, (int?)Slot(await Load(accounts, session), 17)?["id"]);
        }
    }

    [Fact]
    public async Task OrdinaryEnhancementRerollAndInventoryOperationsUseSelectedMaterials()
    {
        using var fixture = await Fixture.Create();
        await using var server = new Host(fixture.Directory);
        using var client = server.CreateClient();
        var accounts = server.Services.GetRequiredService<AccountAdministration>();
        var session = await accounts.OpenSelectedGameSessionAsync();
        var before = await Load(accounts, session);
        var target = Get(before, 202010501);
        var stacks = Get(before, 9255);
        var initial = Fields(before.Items.Single(x => x.InstanceId == target))["opt"]!.ToString().Split(',')[0];
        string Enhance(string key) => $"EnchantSpecialEquipment?sourceISN={target}&heroGroupID=0&equipType=0&materialISN={Encoded($"{stacks}-1")}&cKey={key}";
        var fill = (await Send(client, session, Enhance("fill")))["desc"]!;
        Assert.Equal(0, (int)fill["rt"]!);
        Assert.Equal(200, (int)fill["item"]!["enPt"]!);
        var upgraded = (await Send(client, session, Enhance("promote")))["desc"]!;
        Assert.Equal(1, (int)upgraded["rt"]!);
        Assert.Equal(203010601, (int)upgraded["item"]!["id"]!);
        Assert.Equal(0, (int)upgraded["item"]!["enPt"]!);
        Assert.Equal(initial, upgraded["item"]!["opt"]!.ToString().Split(',')[0]);
        var max = Get(before, 204010701);
        await Send(client, session, Equip(max, 7, "wear"));
        var qty6 = Get(before, 9256);
        var reroll = (await Send(client, session, $"ChangeSpecialEquipmentOption?sourceISN=0&heroGroupID=1&equipType=7&equipYN=1&materialISN={Encoded(qty6.ToString())}&cKey=reroll"))["desc"]!;
        Assert.Equal(204010701, (int)reroll["equip"]!["id"]!);
        Assert.Equal(qty6, (long)reroll["updateItemList"]![0]!["isn"]!);
        var ordinary = Get(before, 201010401);
        var seller = before.Items.First(x => x.ItemId == 203010601).InstanceId;
        await Send(client, session, $"ItemLockAndUnLock?isn={ordinary}&ltype=1&cKey=l");
        await Send(client, session, $"ItemLockAndUnLock?isn={ordinary}&ltype=0&cKey=u");
        var converted = (await Send(client, session, $"ConvertItem?materialISN={Encoded($"{ordinary},{target}")}&cKey=convert"))["desc"]!;
        Assert.Equal(2, converted["attachedItemList"]!.AsArray().Count);
        var sale = (await Send(client, session, $"SellSeveralItems?isnList={Encoded($"{seller}:1,{qty6}:2")}&cKey=sell"))["desc"]!;
        Assert.Equal(2, sale["success"]!.AsArray().Count);
        Assert.DoesNotContain((await Load(accounts, session)).Items, x => x.InstanceId == target || x.InstanceId == seller);
    }

    [Fact]
    public async Task OrdinaryEnhancementKeepsIntermediatePointsAndStopsAtMaterialCap()
    {
        using var fixture = await Fixture.Create();
        GameSession session;
        long singleTarget;
        long batchTarget;
        await using (var server = new Host(fixture.Directory))
        {
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            session = await accounts.OpenSelectedGameSessionAsync();
            var before = await Load(accounts, session);
            singleTarget = Get(before, 202010501);
            batchTarget = Get(before, 201010401);
            var stack = Get(before, 9253);
            var large = Get(before, 9256);
            var gold = before.Balances.Single(x => x.Resource == "gcoin").Amount;
            string Enhance(long gear, long material, int quantity, string key) =>
                $"EnchantSpecialEquipment?sourceISN={gear}&heroGroupID=0&equipType=0&materialISN={Encoded($"{material}-{quantity}")}&cKey={key}";
            var request = Enhance(singleTarget, stack, 5, "partial-250");
            var partial = await Send(client, session, request);
            Assert.True(JsonNode.DeepEquals(partial, await Send(client, session, request)));
            Assert.Equal(0, (int)partial["desc"]!["rt"]!);
            Assert.Equal(250, (int)partial["desc"]!["item"]!["enPt"]!);
            Assert.Equal(25, (long)partial["desc"]!["updateItemList"]![0]!["qty"]!);
            Assert.Equal(gold - 50_000, (long)partial["desc"]!["coin"]!);
            var exact = (await Send(client, session, Enhance(singleTarget, stack, 3, "exact-400")))["desc"]!;
            Assert.Equal(1, (int)exact["rt"]!);
            Assert.Equal(203010601, (int)exact["item"]!["id"]!);
            Assert.Equal(0, (int)exact["item"]!["enPt"]!);
            var capped = (await Send(client, session, Enhance(batchTarget, large, 4, "multi-cap")))["desc"]!;
            Assert.Equal(1, (int)capped["rt"]!);
            Assert.Equal(204010701, (int)capped["item"]!["id"]!);
            Assert.Equal(0, (int)capped["item"]!["enPt"]!);
            Assert.Equal(26, (long)capped["updateItemList"]![0]!["qty"]!);
        }
        await using (var server = new Host(fixture.Directory))
        {
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            var saved = await Load(accounts, await accounts.OpenSelectedGameSessionAsync());
            Assert.Contains(saved.Items, x => x.InstanceId == singleTarget && x.ItemId == 203010601);
            Assert.Contains(saved.Items, x => x.InstanceId == batchTarget && x.ItemId == 204010701);
        }
    }

    [Fact]
    public async Task RefinementUsesFamilyAndCoreAndTicketReplacesTheLiveInstance()
    {
        using var fixture = await Fixture.Create();
        await using var server = new Host(fixture.Directory);
        using var client = server.CreateClient();
        var accounts = server.Services.GetRequiredService<AccountAdministration>();
        var session = await accounts.OpenSelectedGameSessionAsync();
        var before = await Load(accounts, session);
        var target = Get(before, 417060000);
        var fixedMaterial = Get(before, 417080000);
        var optional = Get(before, 409060000);
        var old = Fields(before.Items.Single(x => x.InstanceId == target))["opt"]!.ToString();
        await Send(client, session, $"ItemLockAndUnLock?isn={fixedMaterial}&ltype=1&cKey=lock-material");
        var standard = (await Send(client, session,
            $"AwakenSpecialEquipment?sourceISN={target}&heroGroupID=0&equipType=0&reAwaken=0&materialISN={Encoded(fixedMaterial.ToString())}&cKey=standard"))["desc"]!;
        Assert.Equal(1, (int)standard["rt"]!);
        Assert.Equal(417070000, (int)standard["item"]!["id"]!);
        Assert.Equal(old.Split(',').Take(3).Select(ComparableOption), standard["item"]!["opt"]!.ToString().Split(',').Take(3).Select(ComparableOption));
        Assert.EndsWith("-1", standard["item"]!["opt"]!.ToString().Split(',')[3]);
        Assert.Equal(550, (long)standard["updateItemList"]![0]!["qty"]!);
        await Send(client, session, Equip(target, 7, "equip"));
        await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
        {
            account.Progress.Single(x => x.Name == SpecialEquipmentService.ConfirmationField).ValueJson = "51";
            return new();
        });
        var material = Get(before, 417070000);
        var request = $"AwakenSpecialEquipment?sourceISN=0&heroGroupID=1&equipType=7&reAwaken=1&materialISN={Encoded($"{material},{optional}")}&cKey=great";
        var great = await Send(client, session, request);
        Assert.Equal(2, (int)great["desc"]!["rt"]!);
        Assert.Equal(417080000, (int)great["desc"]!["equip"]!["id"]!);
        Assert.Equal(2, (int)great["desc"]![SpecialEquipmentService.ConfirmationField]!);
        Assert.True(JsonNode.DeepEquals(great, await Send(client, session, request)));
        var after = await Load(accounts, session);
        Assert.Equal(2, (int)server.Services.GetRequiredService<AccountResponses>().Project("Login2", after, 1)["desc"]![SpecialEquipmentService.ConfirmationField]!);
        var ticket = Get(before, 9861);
        var wrongGrade = Get(before, 409080000);
        var ordinary = Get(before, 203010601);
        await Send(client, session, $"UseItem?itemType=347&ticketISN={ticket}&materialISN={wrongGrade}&targetItemID=417060000&cKey=wrong-grade", error: 1);
        await Send(client, session, $"UseItem?itemType=347&ticketISN={ticket}&materialISN={ordinary}&targetItemID=417060000&cKey=ordinary-source", error: 1);
        await Send(client, session, $"UseItem?itemType=347&ticketISN={ticket}&heroGroupID=1&equipType=7&targetItemID=417060000&cKey=wrong-equipped-grade", error: 1);
        var unchanged = await Load(accounts, session);
        Assert.Equal(3, unchanged.Items.Single(x => x.InstanceId == ticket).Quantity);
        Assert.Equal(409080000, unchanged.Items.Single(x => x.InstanceId == wrongGrade).ItemId);
        Assert.Equal(203010601, unchanged.Items.Single(x => x.InstanceId == ordinary).ItemId);
        Assert.Equal(417080000, (int)Slot(unchanged, 7)!["id"]!);
        var material2 = before.Items.Last(x => x.ItemId == 409060000).InstanceId;
        var exchangeRequest = $"UseItem?itemType=347&ticketISN={ticket}&materialISN={material2}&targetItemID=417060000&cKey=exchange";
        var exchangeReceipt = await Send(client, session, exchangeRequest);
        var exchange = exchangeReceipt["desc"]!;
        var replacement = (long)exchange["convertedCTPItem"]!["isn"]!;
        Assert.NotEqual(material2, replacement);
        Assert.Equal(material2, (long)exchange["updateItemList"]![1]!["isn"]!);
        Assert.Equal(0, (long)exchange["updateItemList"]![1]!["qty"]!);
        Assert.Equal(417060000, (int)exchange["updateItemList"]![2]!["id"]!);
        Assert.True(JsonNode.DeepEquals(exchange["convertedCTPItem"], exchange["updateItemList"]![2]));
        Assert.Equal(2, (long)exchange["updateItemList"]![0]!["qty"]!);
        Assert.True(JsonNode.DeepEquals(exchangeReceipt, await Send(client, session, exchangeRequest)));
        var refreshed = await Load(accounts, session);
        Assert.DoesNotContain(refreshed.Items, x => x.InstanceId == material2);
        Assert.Contains(refreshed.Items, x => x.InstanceId == replacement && x.ItemId == 417060000 && x.Quantity == 1);
        var mightyTicket = Get(before, 9871);
        var mightyMaterial = Get(before, 409070000);
        var mighty = (await Send(client, session,
            $"UseItem?itemType=348&ticketISN={mightyTicket}&materialISN={mightyMaterial}&targetItemID=417070000&cKey=mighty-ticket"))["desc"]!;
        Assert.NotEqual(mightyMaterial, (long)mighty["convertedCTPItem"]!["isn"]!);
        Assert.Equal(417070000, (int)mighty["convertedCTPItem"]!["id"]!);
        Assert.Equal(2, (long)mighty["updateItemList"]![0]!["qty"]!);
        var wornTicket = Get(before, 9881);
        var equipped = (await Send(client, session, $"UseItem?itemType=349&ticketISN={wornTicket}&heroGroupID=1&equipType=7&targetItemID=409080000&cKey=worn-ticket"))["desc"]!;
        Assert.Equal(409080000, (int)equipped["equip"]!["id"]!);
        Assert.Equal(2, (long)equipped["updateItemList"]![0]!["qty"]!);
    }

    [Fact]
    public async Task RenewDataPreservesRefinementFlagsInTheClientRefresh()
    {
        using var fixture = await Fixture.Create();
        await using var server = new Host(fixture.Directory);
        using var client = server.CreateClient();
        var accounts = server.Services.GetRequiredService<AccountAdministration>();
        var session = await accounts.OpenSelectedGameSessionAsync();
        var renew = (await Send(client, session, "RenewData"))["desc"]!;
        Assert.Equal(1, (int)renew["specialGearAwakenOpenYn"]!);
        Assert.Equal(1, (int)renew["specialGearAwakenReset"]!);
        Assert.Equal(1, (int)renew["levelupPopupTabOpenYn"]!);
        var sync = (await Send(client, session, "SyncData"))["desc"]!;
        Assert.Null(sync["specialGearAwakenOpenYn"]);
        Assert.Null(sync["specialGearAwakenReset"]);
    }

    [Fact]
    public async Task FailedReceiptCommitAndCrossAccountRequestDoNotConsumeOrWrite()
    {
        using var fixture = await Fixture.Create();
        await using var server = new Host(fixture.Directory);
        using var client = server.CreateClient();
        var accounts = server.Services.GetRequiredService<AccountAdministration>();
        var session = await accounts.OpenSelectedGameSessionAsync();
        var before = await Load(accounts, session);
        var gear = Get(before, 417060000);
        var stack = Get(before, 9256);
        var request = $"ChangeSpecialEquipmentOption?sourceISN={gear}&heroGroupID=0&equipType=0&equipYN=0&materialISN={Encoded(stack.ToString())}&cKey=failed-roll";
        var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER phase30_failure BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'phase30 test'); END");
        await Send(client, session, request, status: HttpStatusCode.BadRequest);
        var after = await Load(accounts, session);
        Assert.Equal(before.Items.Single(x => x.InstanceId == stack).Quantity, after.Items.Single(x => x.InstanceId == stack).Quantity);
        Assert.Equal(before.Items.Single(x => x.InstanceId == gear).DetailsJson, after.Items.Single(x => x.InstanceId == gear).DetailsJson);
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER phase30_failure");
        var success = await Send(client, session, request);
        Assert.True(JsonNode.DeepEquals(success, await Send(client, session, request)));
        var other = await accounts.CreateAsync("Other account");
        await accounts.SelectAsync(other);
        var second = await accounts.OpenSelectedGameSessionAsync();
        await Send(client, second, request, 1);
        Assert.Null(Slot(await Load(accounts, second), 7));
    }

    private static int ComparableOption(string option)
    {
        var fields = option.Split('-').Select(int.Parse).ToArray();
        return fields[1] == 99999 ? fields[2] - fields[0] : fields[2];
    }
    private static string Equip(long serial, int type, string key) =>
        $"UseItem?itemType=7&heroGroupID=1&slotNo=0&equipType={type}&isn={serial}&cKey={key}";
    private static string Encoded(string value) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(value)));
    private static long Get(Account account, int id) => account.Items.First(x => x.ItemId == id).InstanceId;
    private static JsonNode Fields(AccountItem item) => JsonNode.Parse(item.DetailsJson)!;
    private static JsonNode? Slot(Account account, int type) => account.Characters.Select(x => JsonNode.Parse(x.DetailsJson)!)
        .Single(x => (int?)x["gid"] == 1)["equipments"]!.AsArray().SingleOrDefault(x => (int?)x?["type"] == type);
    private static async Task<Account> Load(AccountAdministration accounts, GameSession session) =>
        (await accounts.LoadGameAccountAsync(session.Binding))!;
    private static async Task<JsonObject> Send(HttpClient client, GameSession session, string request, int error = 0, HttpStatusCode status = HttpStatusCode.OK)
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
    private sealed class Host(string path, Func<int, int>? rng = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", path)
            .ConfigureServices(services =>
            {
                services.RemoveAll<SpecialEquipmentService>();
                services.AddSingleton(s => new SpecialEquipmentService(s.GetRequiredService<IHeroGrowthAccountStore>(),
                    s.GetRequiredService<SpecialEquipmentContent>(), s.GetRequiredService<ItemIndexContent>(), rng ?? (upper => upper - 1)));
            });
    }
    private sealed class Fixture : IDisposable
    {
        private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mff-special-equipment"));
        public string Directory { get; } = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        public static async Task<Fixture> Create()
        {
            var fixture = new Fixture();
            try { await DevelopmentScenarios.CreateAsync(fixture.Directory, Content, specialEquipment: true); return fixture; }
            catch { fixture.Dispose(); throw; }
        }
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Path.GetDirectoryName(Path.GetFullPath(Directory)) == Root && System.IO.Directory.Exists(Directory))
                System.IO.Directory.Delete(Directory, true);
        }
    }
}
