using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task LocalNicknameUsesStarterAndPurchasedTicketsAcrossRestart()
    {
        const string firstName = "行动特工";
        const string secondName = "New Agent 特工";
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-20T03:00:00Z"));
        string firstRequest;
        JsonObject receipt;
        long accountId;
        long otherId;

        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            accountId = await accounts.CreateAsync("Nickname owner");
            otherId = await accounts.CreateAsync("Other isolated player");
            await accounts.SelectAsync(accountId);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var serial = (await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                // Preserve imported private profile data, separate from the local nickname.
                var stored = account.Progress.Single(row => row.Name == "accountInfo");
                var profile = JsonNode.Parse(stored.ValueJson)!.AsObject();
                profile["nick"] = PlayerProfile.EncodeNickname("Historic fixture");
                profile["futureField"] = 99;
                stored.ValueJson = profile.ToJsonString();
                CurrencyChanges.Add(account, "gcashFree", 500);
                return new[] { account.Items.Single(item => item.ItemId == 8002).InstanceId };
            }))![0];
            Assert.Equal($"Agent{accountId}", await LoginNickname(http, session));
            firstRequest = RenameWire(serial, firstName, "rename-first");

            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER local_rename_fixture_failure BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'nickname fixture failure'); END
                    """);
            await Send(http, session, firstRequest, status: HttpStatusCode.BadRequest);
            Assert.Equal($"Agent{accountId}", await LoginNickname(http, session));
            Assert.Contains((await Read(accounts, session)).Items, row => row.InstanceId == serial && row.ItemId == 8002);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER local_rename_fixture_failure");

            receipt = await Send(http, session, firstRequest);
            Assert.Equal(PlayerProfileService.NicknameTicketType, (int)receipt["desc"]!["itemtype"]!);
            Assert.Equal(serial, (long)receipt["desc"]!["isn"]!);
            Assert.Equal(0, (int)receipt["desc"]!["itemQty"]!);
            Assert.Equal(firstName, await LoginNickname(http, session));

            await Send(http, session, "BuyGoods?goodsID=30500&cKey=nickname-ticket-purchase");
            var afterPurchase = await Read(accounts, session);
            Assert.Equal(0, afterPurchase.Balances.Single(row => row.Resource == "gcashFree").Amount);
            var paidTicket = Assert.Single(afterPurchase.Items, item => item.ItemId == 8001);
            await Send(http, session, RenameWire(paidTicket.InstanceId, secondName, "rename-second"));
            Assert.True(JsonNode.DeepEquals(receipt, await Send(http, session, firstRequest)));
            Assert.Equal(secondName, await LoginNickname(http, session));

            var current = await Read(accounts, session);
            Assert.DoesNotContain(current.Items, item => PlayerProfileService.IsNicknameTicket(item.ItemId));
            Assert.Equal(99, (int)Saved(current, "accountInfo")["futureField"]!);
            Assert.Equal(PlayerProfile.EncodeNickname("Historic fixture"), (string?)Saved(current, "accountInfo")["nick"]);

            await accounts.SelectAsync(otherId);
            var other = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal($"Agent{otherId}", await LoginNickname(http, other));
            Assert.Contains((await Read(accounts, other)).Items, row => row.ItemId == 8002);
            await accounts.SelectAsync(accountId);
        }

        await using (var restarted = fixture.Start(clock))
        {
            using var http = restarted.CreateClient();
            var session = await Admin(restarted).OpenSelectedGameSessionAsync();
            Assert.Equal(secondName, await LoginNickname(http, session));
            Assert.True(JsonNode.DeepEquals(receipt, await Send(http, session, firstRequest)));
            Assert.Equal(secondName, await LoginNickname(http, session));
        }
    }

    [Fact]
    public async Task ServerPushSettingPersistsUnderTheConnectedAccount()
    {
        using var fixture = await Fixture.Create();
        long otherId;
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            otherId = await accounts.CreateAsync("Settings isolation");
            var request = $"SaveOption?cID=fixture&uID={otherId}&srvPush=";
            await Send(http, session, request + "1");
            Assert.True((bool)Saved(await Read(accounts, session), PlayerProfileService.OptionsFragment)["serverPush"]!);
            await Send(http, session, request + "0");
            Assert.False((bool)Saved(await Read(accounts, session), PlayerProfileService.OptionsFragment)["serverPush"]!);
        }

        await using (var restarted = fixture.Start())
        {
            using var http = restarted.CreateClient();
            var accounts = Admin(restarted);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.False((bool)Saved(await Read(accounts, session), PlayerProfileService.OptionsFragment)["serverPush"]!);
            await accounts.SelectAsync(otherId);
            var other = await accounts.OpenSelectedGameSessionAsync();
            Assert.DoesNotContain((await Read(accounts, other)).Progress, row => row.Name == PlayerProfileService.OptionsFragment);
        }
    }

    [Fact]
    public async Task FixedShieldExperienceRewardUsesTheAccountTransactionAndSurvivesRestart()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-20T03:00:00Z"));
        string request;
        JsonObject receipt;

        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var mailbox = server.Services.GetRequiredService<MailboxService>();
            var rewards = server.Services.GetRequiredService<RewardInventory>();
            Assert.True(rewards.CanGrantFixed(ShieldProgression.RewardType, 0));
            Assert.False(rewards.CanGrantFixed(ShieldProgression.RewardType, 1));
            var mail = (await accounts.ExecuteAsync(session.Binding, (player, now) =>
            {
                var profile = player.Progress.Single(row => row.Name == "accountInfo");
                var saved = JsonNode.Parse(profile.ValueJson)!.AsObject();
                saved["sLv"] = 1;
                saved["sExp"] = 0;
                profile.ValueJson = saved.ToJsonString();
                player.Balances.Single(row => row.Resource == "ge").Amount = 23;
                player.Balances.Single(row => row.Resource == "gmaxE").Amount = 40;
                // Use the existing receipt-backed mail flow to exercise the reward type.
                // This test attachment is synthetic and does not define a source of game XP.
                return new[] { mailbox.QueueNormal(player, 10, now, now + 60, new MailReward(ShieldProgression.RewardType, 0, 420)) };
            }))![0];
            request = $"AcquireMailItem?mailNo={mail}&chosenType=2&cKey=shield-reward";
            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER shield_reward_fixture_failure BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'shield level fixture failure'); END
                    """);
            await Send(http, session, request, status: HttpStatusCode.BadRequest);
            var old = await Read(accounts, session);
            Assert.Equal(1, (int)Saved(old, "accountInfo")["sLv"]!);
            Assert.Equal(23, old.Balances.Single(row => row.Resource == "ge").Amount);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER shield_reward_fixture_failure");

            receipt = await Send(http, session, request);
            Assert.Equal(41, (long)receipt["desc"]!["energy"]!);
            Assert.Equal(41, (long)receipt["desc"]!["maxEnergy"]!);
        }

        await using (var restarted = fixture.Start(clock))
        {
            using var http = restarted.CreateClient();
            var accounts = Admin(restarted);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(receipt, await Send(http, session, request)));
            var login = (await Send(http, session, "Login"))["desc"]!;
            Assert.Equal(2, (int)login["accountInfo"]!["sLv"]!);
            Assert.Equal(15, (int)login["accountInfo"]!["sExp"]!);
            var achievements = (await Send(http, session, "GetAchievementList"))["desc"]!;
            Assert.Equal(2, (int)achievements["shieldLevel"]!);
            Assert.Equal(15, (int)achievements["shieldExp"]!);
            var refresh = await Send(http, session, "GetShieldLevelUpInfo");
            Assert.True(JsonNode.DeepEquals(await Send(http, session, "GetGoodsList"), refresh));
        }
    }

    private static string RenameWire(long serial, string name, string request) =>
        $"UseItem?isn={serial}&itemType=306&nick={Uri.EscapeDataString(PlayerProfile.EncodeNickname(name))}&cKey={request}";

    private static async Task<string> LoginNickname(HttpClient http, GameSession session) =>
        System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(
            (string)(await Send(http, session, "Login"))["desc"]!["accountInfo"]!["nick"]!));
}
