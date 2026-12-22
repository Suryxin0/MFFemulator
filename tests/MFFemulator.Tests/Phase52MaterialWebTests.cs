using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task TypeMaterialConversionAutoAndDisassemblyCommitOnceAndSurviveRestart()
    {
        const long baseSerial = 900001;
        const long gradeThreeSerial = 900003;
        const long gradeFiveSerial = 900005;
        const string direct = "ConvertHeroAttributeEnchantKit?isn=900001&count=10&cKey=direct-conversion";
        using var fixture = await Fixture.Create();
        JsonObject first;
        JsonObject disassembled;
        string disassembly;
        long accountId;
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            accountId = session.Binding.AccountId;
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                account.Items.RemoveAll(x => x.ItemType == 116);
                account.Balances.Single(x => x.Resource == "gcoin").Amount = 1_000_000;
                account.Items.Add(TypeKit(account, baseSerial, 1160001, 100));
                account.Items.Add(TypeKit(account, 900002, 1160002, 5));
                account.Items.Add(TypeKit(account, gradeThreeSerial, 1160003, 2));
                account.Items.Add(TypeKit(account, gradeFiveSerial, 1160005, 1));
                return new JsonObject();
            });

            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailMaterialReceipt BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT,'test'); END;");
            await Send(http, session, direct, HttpStatusCode.BadRequest);
            var failed = await Read(accounts, session);
            Assert.Equal(100, failed.Items.Single(x => x.InstanceId == baseSerial).Quantity);
            Assert.Equal(1_000_000, failed.Balances.Single(x => x.Resource == "gcoin").Amount);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailMaterialReceipt;");

            first = await Send(http, session, direct);
            var desc = first["desc"]!;
            Assert.Equal(50, (long)desc["success"]![0]!["qty"]!);
            Assert.Equal(50, (long)desc["useConvertItemList"]![0]!["count"]!);
            var gradeTwo = Assert.Single(desc["updateItem"]!.AsArray())!;
            Assert.Equal(15, (long)gradeTwo["qty"]!);
            Assert.Equal(900_000, (long)desc["ugi"]!["gcoin"]!);

            var materials = Encode($"{gradeTwo["isn"]}:15,{gradeThreeSerial}:2");
            var converted = await Send(http, session,
                $"AutoConvertHeroAttributeEnchantKit?targetItemID=1160004&targetCount=1&materials={materials}&cKey=auto");
            var automatic = converted["desc"]!;
            var gradeFour = automatic["updateItemList"]![0]!;
            Assert.Equal(1160004, (int)gradeFour["id"]!);
            Assert.Equal(1, (long)gradeFour["qty"]!);
            Assert.Equal(1160004, (int)automatic["attachedItemList"]![0]!["value"]!);
            Assert.Equal(835_000, (long)automatic["ugi"]!["gcoin"]!);

            disassembly = $"DisassembleHeroAttributeEnchantMaterial?isnList={Encode($"{gradeFour["isn"]}:1,{gradeFiveSerial}:1")}&cKey=disassemble";
            disassembled = await Send(http, session, disassembly);
            var broken = disassembled["desc"]!;
            Assert.Equal(800, (long)broken["updateItem"]![0]!["qty"]!);
            Assert.Equal(2, broken["success"]!.AsArray().Count);
            Assert.All(broken["success"]!.AsArray(), x => Assert.Equal(0, (long)x!["qty"]!));
            Assert.Equal(799_000, (long)broken["ugi"]!["gcoin"]!);
        }

        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(disassembled, await Send(http, session, disassembly)));
            var next = await Send(http, session, direct.Replace("cKey=direct-conversion", "cKey=second-conversion"));
            Assert.Equal(750, (long)next["desc"]!["success"]![0]!["qty"]!);
            Assert.True(JsonNode.DeepEquals(first, await Send(http, session, direct)));
            var saved = await Read(accounts, session);
            var source = Assert.Single(saved.Items, x => x.InstanceId == baseSerial);
            Assert.Equal(750, source.Quantity);
            Assert.True((bool)JsonNode.Parse(source.DetailsJson)!["unknown"]!["keep"]!);
            Assert.Equal(699_000, saved.Balances.Single(x => x.Resource == "gcoin").Amount);

            var other = await accounts.CreateAsync("Separate type material account");
            await accounts.SelectAsync(other);
            await Send(http, await accounts.OpenSelectedGameSessionAsync(), direct, error: 1);
            await accounts.SelectAsync(accountId);
            await accounts.ResetAsync(accountId);
            var reset = await accounts.OpenSelectedGameSessionAsync();
            await accounts.ExecuteAsync(reset.Binding, (account, _) =>
            {
                account.Items.Add(TypeKit(account, baseSerial, 1160001, 60));
                return new JsonObject();
            });
            var afterReset = await Send(http, reset, direct);
            Assert.Equal(10, (long)afterReset["desc"]!["success"]![0]!["qty"]!);
        }
    }

    [Fact]
    public async Task EmblemCreationConsumesFragmentsAndPreservesAnExistingEmblemAcrossRestart()
    {
        using var fixture = await Fixture.Create();
        EmblemDefinition recipe;
        long expectedRemaining;
        string request;
        JsonObject made;
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var current = await Read(accounts, session);
            var owned = Saved(current, EmblemService.StateField)["emblemList"]!.AsArray()
                .Select(x => (int)x!["emblemID"]!).ToHashSet();
            recipe = server.Services.GetRequiredService<EmblemContent>().Emblems.Values.First(x => !owned.Contains(x.EmblemId));
            var item = server.Services.GetRequiredService<ItemIndexContent>().Items.Single(x => x.ItemId == recipe.MapId);
            var existing = current.Items.Where(x => x.ItemId == recipe.MapId).Sum(x => x.Quantity);
            expectedRemaining = existing + 3;
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack, recipe.EmblemToMapQty + 3);
                return new JsonObject();
            });
            request = $"MakeEmblem?emblem={recipe.EmblemId}&cKey=make-emblem";
            made = await Send(http, session, request);
            Assert.Equal(recipe.EmblemId, (int)made["desc"]!["emblemInfo"]!["emblemID"]!);
            Assert.Equal(1, (int)made["desc"]!["emblemInfo"]!["level"]!);
            Assert.Equal(expectedRemaining, (await Read(accounts, session)).Items.Where(x => x.ItemId == recipe.MapId).Sum(x => x.Quantity));
        }

        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(made, await Send(http, session, request)));
            var repeat = await Send(http, session, request.Replace("cKey=make-emblem", "cKey=existing-emblem"));
            Assert.Empty(repeat["desc"]!["updateItemList"]!.AsArray());
            var login = await Send(http, session, "Login");
            var emblems = login["desc"]![EmblemService.StateField]!["emblemList"]!.AsArray();
            Assert.Single(emblems, x => (int)x!["emblemID"]! == recipe.EmblemId);
            Assert.Equal(expectedRemaining, (await Read(accounts, session)).Items.Where(x => x.ItemId == recipe.MapId).Sum(x => x.Quantity));
        }
    }

    private static AccountItem TypeKit(Account account, long serial, int id, long amount) => new()
    {
        AccountId = account.Id, InstanceId = serial, ItemId = id, ItemType = 116, Quantity = amount,
        DetailsJson = "{\"unknown\":{\"keep\":true}}",
    };
}
