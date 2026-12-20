using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task InventoryExpansionCommitsCapacityCrystalSpendAndReceiptTogether()
    {
        using var fixture = await Fixture.Create();
        const string firstRequest = "ExpandInventory?cash=100&cKey=inventory-expand-first";
        const string secondRequest = "ExpandInventory?cash=100&cKey=inventory-expand-second";
        JsonObject firstReceipt;
        int initialSlots;
        long otherId;
        long ownerId;

        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            ownerId = await accounts.CreateAsync("Inventory capacity owner");
            otherId = await accounts.CreateAsync("Inventory capacity observer");
            await accounts.SelectAsync(ownerId);
            var session = await accounts.OpenSelectedGameSessionAsync();
            initialSlots = (int)Saved(await Read(accounts, session), "maxis");
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                account.Balances.Single(row => row.Resource == "gcashFree").Amount = 140;
                account.Balances.Single(row => row.Resource == "gcashPay").Amount = 150;
                return new JsonObject();
            });

            var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER capacity_fixture_failure BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'inventory capacity fixture failure'); END
                    """);
            await Send(http, session, firstRequest, status: HttpStatusCode.BadRequest);
            var unchanged = await Read(accounts, session);
            Assert.Equal(initialSlots, (int)Saved(unchanged, "maxis"));
            Assert.Equal(140, unchanged.Balances.Single(row => row.Resource == "gcashFree").Amount);
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER capacity_fixture_failure");

            firstReceipt = await Send(http, session, firstRequest);
            AssertExpansion(firstReceipt, initialSlots + 10, 40, 150);
            AssertExpansion(await Send(http, session, secondRequest), initialSlots + 20, 0, 90);
            Assert.True(JsonNode.DeepEquals(firstReceipt, await Send(http, session, firstRequest)));
            AssertExpansion(await Send(http, session, "Login"), initialSlots + 20, 0, 90);

            await accounts.SelectAsync(otherId);
            var other = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal(initialSlots, (int)(await Send(http, other, "Login"))["desc"]!["maxis"]!);
            await accounts.SelectAsync(ownerId);
        }

        await using (var restarted = fixture.Start())
        {
            using var http = restarted.CreateClient();
            var session = await Admin(restarted).OpenSelectedGameSessionAsync();
            AssertExpansion(await Send(http, session, "Login"), initialSlots + 20, 0, 90);
            Assert.True(JsonNode.DeepEquals(firstReceipt, await Send(http, session, firstRequest)));
            AssertExpansion(await Send(http, session, "Login"), initialSlots + 20, 0, 90);
        }
    }

    [Fact]
    public async Task AdditionalTargetVersionIconCanBeGrantedConsumedSelectedAndReloaded()
    {
        const int iconId = 8101;
        using var fixture = await Fixture.Create();
        string use;
        JsonObject receipt;

        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var current = await Read(accounts, session);
            var delivery = server.Services.GetRequiredService<GameMasterDelivery>();
            Assert.Equal(GrantRoute.Mail, await delivery.GrantAsync(current.Id, current.Generation, iconId));
            Assert.DoesNotContain((await Read(accounts, session)).Items, row => row.ItemId == iconId);
            var mailNo = AssertGmMail(Assert.Single(await GmInbox(http, session), row => (int?)row?["aID"] == iconId), iconId);

            var otherId = await accounts.CreateAsync("Unrelated icon recipient");
            await accounts.SelectAsync(otherId);
            var other = await accounts.OpenSelectedGameSessionAsync();
            Assert.DoesNotContain(await GmInbox(http, other), row => (int?)row?["aID"] == iconId || (long?)row?["no"] == mailNo);
            await Send(http, other, GmClaim(mailNo), error: 1);
            Assert.DoesNotContain((await Read(accounts, other)).Items, row => row.ItemId == iconId);
            await accounts.SelectAsync(current.Id);

            var acquired = await Send(http, session, GmClaim(mailNo));
            Assert.Equal(mailNo, (long)acquired["desc"]!["no"]!);
            var item = Assert.Single((await Read(accounts, session)).Items, row => row.ItemId == iconId);
            var responseItem = Assert.Single(acquired["desc"]!["updateItemList"]!.AsArray())!;
            Assert.Equal(item.InstanceId, (long)responseItem["isn"]!);
            Assert.Equal(iconId, (int)responseItem["id"]!);
            Assert.True(JsonNode.DeepEquals(acquired, await Send(http, session, GmClaim(mailNo))));
            Assert.DoesNotContain(await GmInbox(http, session), row => (long?)row?["no"] == mailNo);
            use = $"UseItem?isn={item.InstanceId}&itemType=324&cKey=use-anniversary-icon";
            receipt = await Send(http, session, use);
            Assert.Equal(item.InstanceId, (long)receipt["desc"]!["isn"]!);
            Assert.Equal(0, (long)receipt["desc"]!["qty"]!);
            Assert.Equal(iconId, (int)receipt["desc"]!["repIcon"]!);
            var selected = await Send(http, session, $"SetRepIcon?itemId={iconId}&cKey=select-anniversary-icon");
            Assert.Equal(iconId, (int)selected["desc"]!["repIconId"]!);
        }

        await using (var restarted = fixture.Start())
        {
            using var http = restarted.CreateClient();
            var accounts = Admin(restarted);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var login = await Send(http, session, "Login");
            Assert.Equal(iconId, (int)login["desc"]!["accountInfo"]!["repIconId"]!);
            Assert.Single(login["desc"]!["repIconList"]!.AsArray(), node => (int?)node == iconId);
            Assert.True(JsonNode.DeepEquals(receipt, await Send(http, session, use)));
            Assert.DoesNotContain((await Read(accounts, session)).Items, row => row.ItemId == iconId);
        }
    }

    [Fact]
    public async Task PurchasedLobbyThemeActivationAndSelectionSurviveReceiptReplayAndRestart()
    {
        const int defaultTheme = 18001;
        const int newTheme = 18002;
        using var fixture = await Fixture.Create();
        string activate;
        JsonObject activationReceipt;

        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var login = (await Send(http, session, "Login2"))["desc"]!;
            Assert.Equal(defaultTheme, (int)login[LobbyThemeService.SelectedField]!);
            Assert.DoesNotContain(login[LobbyThemeService.OwnedField]!.AsArray(), row => (int?)row == newTheme);
            var catalog = server.Services.GetRequiredService<ShopCatalog>();
            Assert.True(catalog.Offers.TryGetValue(560002, out var offer));
            Assert.Equal(newTheme, offer.Reward.Value);
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                account.Balances.Single(row => row.Resource == "gcashFree").Amount = 500;
                return new JsonObject();
            });
            await Send(http, session, "BuyGoods?goodsID=560002&cKey=buy-lobby-theme");
            var afterPurchase = await Read(accounts, session);
            Assert.Equal(0, afterPurchase.Balances.Single(row => row.Resource == "gcashFree").Amount);
            var item = Assert.Single(afterPurchase.Items, row => row.ItemId == newTheme);
            Assert.Equal(LobbyThemeService.ItemType, item.ItemType);
            activate = $"UseItem?isn={item.InstanceId}&itemType={item.ItemType}&cKey=activate-lobby-theme";

            var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER lobby_theme_fixture_failure BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'lobby theme fixture failure'); END
                    """);
            await Send(http, session, activate, status: HttpStatusCode.BadRequest);
            Assert.Contains((await Read(accounts, session)).Items, row => row.InstanceId == item.InstanceId);
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER lobby_theme_fixture_failure");

            activationReceipt = await Send(http, session, activate);
            var change = activationReceipt["desc"]!;
            Assert.Equal(newTheme, (int)change["lobbyThemeID"]!);
            Assert.Equal(defaultTheme, (int)change[LobbyThemeService.SelectedField]!);
            Assert.Equal(0, (long)change["qty"]!);
            Assert.Equal(item.InstanceId, (long)change["isn"]!);
            var selected = await Send(http, session, $"SetLobbyTheme?lobbyThemeID={newTheme}&cKey=select-lobby-theme");
            Assert.Equal(newTheme, (int)selected["desc"]![LobbyThemeService.SelectedField]!);
            var restartedLogin = (await Send(http, session, "Login2"))["desc"]!;
            Assert.Equal(newTheme, (int)restartedLogin[LobbyThemeService.SelectedField]!);
            Assert.Single(restartedLogin[LobbyThemeService.OwnedField]!.AsArray(), row => (int?)row == newTheme);
        }

        await using (var restarted = fixture.Start())
        {
            using var http = restarted.CreateClient();
            var accounts = Admin(restarted);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(activationReceipt, await Send(http, session, activate)));
            Assert.Equal(newTheme, (int)(await Send(http, session, "Login2"))["desc"]![LobbyThemeService.SelectedField]!);
            Assert.DoesNotContain((await Read(accounts, session)).Items, row => row.ItemId == newTheme);
        }
    }

    [Fact]
    public async Task ArtifactPrimaryWeightChangesAffectNewInstancesAcrossRestart()
    {
        const string key = "artifact.primary:0";
        const int artifactId = 503008201;
        using var fixture = await Fixture.Create();
        long oldInstance;
        long pendingMail;
        string oldOption;
        int selectedAbility;

        await using (var server = fixture.Start(draw: _ => 0))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var configuration = server.Services.GetRequiredService<RewardConfiguration>();
            var primary = configuration.Find(key)!;
            selectedAbility = primary.Pool.Default[^1].Value;
            var revised = new int[primary.Pool.Default.Count];
            revised[^1] = primary.Pool.Scale;
            Assert.Null(configuration.Update(key, primary.EditVersion, revised));
            Assert.True(configuration.Find(key)!.Pending);

            var delivery = server.Services.GetRequiredService<GameMasterDelivery>();
            var previous = await Read(accounts, session);
            Assert.Equal(GrantRoute.Mail, await delivery.GrantAsync(previous.Id, previous.Generation, artifactId));
            var firstMail = AssertGmMail(Assert.Single(await GmInbox(http, session), row => (int?)row?["aID"] == artifactId), artifactId);
            await Send(http, session, GmClaim(firstMail));
            var item = Assert.Single((await Read(accounts, session)).Items, row => row.ItemId == artifactId);
            oldInstance = item.InstanceId;
            oldOption = ArtifactOption(item);
            Assert.StartsWith($"0-{primary.Pool.Default[0].Value}-", oldOption);
            Assert.Equal(GrantRoute.Mail, await delivery.GrantAsync(previous.Id, previous.Generation, artifactId));
            pendingMail = AssertGmMail(Assert.Single(await GmInbox(http, session), row => (int?)row?["aID"] == artifactId), artifactId);
            Assert.Single((await Read(accounts, session)).Items, row => row.ItemId == artifactId);
        }

        await using (var restarted = fixture.Start(draw: _ => 0))
        {
            using var http = restarted.CreateClient();
            var accounts = Admin(restarted);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var configuration = restarted.Services.GetRequiredService<RewardConfiguration>();
            Assert.False(configuration.Find(key)!.Pending);
            Assert.Equal(pendingMail, AssertGmMail(Assert.Single(await GmInbox(http, session), row => (int?)row?["aID"] == artifactId), artifactId));
            await Send(http, session, GmClaim(pendingMail));
            var items = (await Read(accounts, session)).Items.Where(row => row.ItemId == artifactId).ToArray();
            Assert.Equal(oldOption, ArtifactOption(Assert.Single(items, row => row.InstanceId == oldInstance)));
            Assert.StartsWith($"0-{selectedAbility}-", ArtifactOption(Assert.Single(items, row => row.InstanceId != oldInstance)));
        }
    }

    private static string ArtifactOption(AccountItem item) => (string)JsonNode.Parse(item.DetailsJson)!["opt"]!;

    [Fact]
    public async Task IndividualIso8EnhancementMaterialsAreGrantedAndConsumedAsSeparateInstances()
    {
        const int materialId = 7001;
        const int stoneId = 20001001;
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start(draw: _ => 0);
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var initial = await Read(accounts, session);
        var delivery = server.Services.GetRequiredService<GameMasterDelivery>();
        Assert.Equal(GrantRoute.Mail, await delivery.GrantAsync(initial.Id, initial.Generation, stoneId));
        for (var i = 0; i < 2; i++)
            Assert.Equal(GrantRoute.Mail, await delivery.GrantAsync(initial.Id, initial.Generation, materialId));
        Assert.DoesNotContain((await Read(accounts, session)).Items, row =>
            (row.ItemId is materialId or stoneId) && initial.Items.All(old => old.InstanceId != row.InstanceId));
        var mails = await GmInbox(http, session);
        var stoneMail = AssertGmMail(Assert.Single(mails, row => (int?)row?["aID"] == stoneId), stoneId);
        var materialsMail = mails.Where(row => (int?)row?["aID"] == materialId).Select(row => AssertGmMail(row, materialId)).ToArray();
        Assert.Equal(2, materialsMail.Distinct().Count());
        await Send(http, session, GmClaim(stoneMail));
        foreach (var number in materialsMail)
            await Send(http, session, GmClaim(number));
        var inventory = (await Read(accounts, session)).Items;
        var stone = Assert.Single(inventory, row => row.ItemId == stoneId && initial.Items.All(old => old.InstanceId != row.InstanceId));
        var materials = inventory.Where(row => row.ItemId == materialId && initial.Items.All(old => old.InstanceId != row.InstanceId)).ToArray();
        Assert.Equal(2, materials.Length);
        Assert.All(materials, row =>
        {
            Assert.Equal(Iso8Service.IndividualEnhancementMaterialType, row.ItemType);
            Assert.Equal(1, row.Quantity);
        });
        var operation = $"EnchantISO8?sourceISN={stone.InstanceId}&materialISN={materials[0].InstanceId}-1&cnt=1&tcnt=1&isQuick=0&cKey=individual-iso8-material";
        var receipt = await Send(http, session, operation);
        Assert.Equal(stone.InstanceId, (long)receipt["desc"]!["isn"]!);
        Assert.True(JsonNode.DeepEquals(receipt, await Send(http, session, operation)));
        inventory = (await Read(accounts, session)).Items;
        Assert.DoesNotContain(inventory, row => row.InstanceId == materials[0].InstanceId);
        Assert.Contains(inventory, row => row.InstanceId == materials[1].InstanceId);
    }

    private static async Task<JsonArray> GmInbox(HttpClient client, GameSession session) =>
        (await Send(client, session, "GetMailList"))["desc"]!["mailList"]!.AsArray();

    private static long AssertGmMail(JsonNode? row, int itemId)
    {
        Assert.NotNull(row);
        Assert.Equal(1, (int)row["sType"]!);
        Assert.Equal(100, (int)row["aType"]!);
        Assert.Equal(itemId, (int)row["aID"]!);
        Assert.Equal(1, (int)row["aQty"]!);
        return (long)row["no"]!;
    }

    private static string GmClaim(long number) => $"AcquireMailItem?mailNo={number}&chosenType=2&cKey=gm-mail-{number}";

    private static void AssertExpansion(JsonObject reply, int slots, long free, long paid)
    {
        var desc = reply["desc"]!;
        Assert.Equal(slots, (int)desc["maxis"]!);
        Assert.Equal(free, (long)desc["ugi"]!["gcashFree"]!);
        Assert.Equal(paid, (long)desc["ugi"]!["gcashPay"]!);
    }
}
