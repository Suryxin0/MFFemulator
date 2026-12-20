using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Social;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task FriendsSearchRequestAcceptAndDeleteUseBothCurrentAccountsAcrossRestart()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            GameSession alice, bob, cara;
            string deleteRequest;
            JsonObject deleted;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                alice = await Open(admin, "Alice account");
                bob = await Open(admin, "Bob account");
                cara = await Open(admin, "Cara account");
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(
                    bob.Binding.AccountId, "test-public-nickname", (account, _) =>
                    {
                        account.Progress.Add(new AccountProgress { Name = PlayerProfile.NicknameFragment, ValueJson = JsonSerializer.Serialize("远星") });
                        return new GameMasterMutation<bool>(true, "");
                    });

                var bobId = bob.Binding.AccountId;
                var aliceId = alice.Binding.AccountId;
                var caraId = cara.Binding.AccountId;
                var encoded = PlayerProfile.EncodeNickname("远星");
                var search = await FriendSend(client, alice, $"SearchUID?targetNick={Uri.EscapeDataString(encoded)}");
                Assert.Equal(bobId, (long)search["targetUser"]!["uID"]!);
                Assert.Equal(encoded, (string?)search["targetUser"]!["nick"]);
                var publicProfile = await FriendSend(client, alice, $"ViewBuddyInfo?buddyUID={bobId}");
                Assert.Equal(encoded, (string?)publicProfile["accountInfo"]!["nick"]);
                Assert.Null(publicProfile["accountInfo"]!["coin"]);
                Assert.Null(publicProfile["ugi"]);
                Assert.DoesNotContain(publicProfile["inventory"]!.AsArray(), item => (int?)item?["type"] == 100);
                var ranking = (await FriendSend(client, alice, "GetAgentLevelRank?version=0"))["agrank"]!.AsArray();
                Assert.Equal(encoded, (string?)Assert.Single(ranking, row => (long?)row?["uid"] == bobId)!["nick"]);

                var outgoing = await FriendSend(client, alice, $"ReqBuddyAll?targetUIDs={bobId},{caraId}&cKey=invite");
                Assert.Equal($"{bobId},{caraId}", (string?)outgoing["buddy"]);
                Assert.Empty(FriendIds(await FriendSend(client, alice, "ListSuggestionBuddy?"), "suggestion"));
                Assert.Equal(new[] { aliceId }, FriendIds(await FriendSend(client, bob, "ListReqBuddy?"), "reqBuddy"));
                Assert.Empty(FriendIds(await FriendSend(client, bob, "ListBuddy?"), "buddies"));

                var refusedOne = await FriendSend(client, cara, $"AcceptBuddy?target={aliceId}&deny=1&cKey=refuse-one");
                Assert.Equal(aliceId, (long)refusedOne["deny"]!);
                await FriendSend(client, alice, $"ReqBuddy?target={caraId}&cKey=reinvite-cara");
                var refused = await FriendSend(client, cara, "AcceptBuddyAll?deny=1&cKey=refuse");
                Assert.Equal(aliceId.ToString(), (string?)refused["deny"]);
                Assert.Empty(FriendIds(await FriendSend(client, cara, "ListReqBuddy?"), "reqBuddy"));

                var accept = $"AcceptBuddy?target={aliceId}&deny=0&cKey=accept";
                var accepted = await FriendSend(client, bob, accept);
                Assert.Equal(aliceId, (long)accepted["add"]!);
                Assert.True(JsonNode.DeepEquals(accepted, await FriendSend(client, bob, accept)));
                Assert.Equal(new[] { bobId }, FriendIds(await FriendSend(client, alice, "ListBuddy?"), "buddies"));
                Assert.Equal(new[] { aliceId }, FriendIds(await FriendSend(client, bob, "ListBuddy?"), "buddies"));
                Assert.Empty(FriendIds(await FriendSend(client, cara, "ListBuddy?"), "buddies"));

                var faultContexts = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var fault = await faultContexts.CreateDbContextAsync())
                {
                    await fault.Database.ExecuteSqlRawAsync("""
                        CREATE TRIGGER friendship_test_failure BEFORE DELETE ON Friendships
                        BEGIN SELECT RAISE(ABORT, 'test delete rollback'); END;
                        """);
                    var friendships = server.Services.GetRequiredService<ActiveFriendships>();
                    const string failedReceipt = "friendship-test-rollback";
                    await Assert.ThrowsAsync<DbUpdateException>(() => friendships.DeleteAsync(
                        alice.Binding, bobId, failedReceipt, (_, _) => new JsonObject(), default));
                    Assert.False(await fault.HeroGrowthReceipts.AnyAsync(row => row.RequestKey == failedReceipt));
                    Assert.Equal(new[] { bobId }, FriendIds(await FriendSend(client, alice, "ListBuddy?"), "buddies"));
                    await fault.Database.ExecuteSqlRawAsync("DROP TRIGGER friendship_test_failure");
                }

                deleteRequest = $"DeleteBuddy?target={bobId}&cKey=delete";
                deleted = await FriendSend(client, alice, deleteRequest);
                Assert.Equal(bobId, (long)deleted["deleteBuddy"]!);
                Assert.Equal(1, (int)deleted["deleteBuddyCount"]!);

                await FriendSend(client, alice, $"ReqBuddy?target={bobId}&cKey=invite-again");
                await FriendSend(client, bob, $"AcceptBuddyAll?targetUIDs={aliceId}&deny=0&cKey=accept-again");
            }

            await using var reopened = new WarServer(directory, clock: clock);
            using var resumed = reopened.CreateClient();
            Assert.True(JsonNode.DeepEquals(deleted, await FriendSend(resumed, alice, deleteRequest)));
            Assert.Equal(new[] { bob.Binding.AccountId }, FriendIds(await FriendSend(resumed, alice, "ListBuddy?"), "buddies"));

            var restarted = reopened.Services.GetRequiredService<AccountAdministration>();
            await restarted.ResetAsync(bob.Binding.AccountId);
            Assert.Empty(FriendIds(await FriendSend(resumed, alice, "ListBuddy?"), "buddies"));
            await restarted.SelectAsync(bob.Binding.AccountId);
            var resetBob = await restarted.OpenSelectedGameSessionAsync();
            Assert.NotEqual(bob.Binding.Generation, resetBob.Binding.Generation);
            Assert.Empty(FriendIds(await FriendSend(resumed, resetBob, "ListBuddy?"), "buddies"));

            var contexts = reopened.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using var db = await contexts.CreateDbContextAsync();
            var historical = await db.Friendships.SingleAsync();
            Assert.Equal(bob.Binding.Generation, historical.SecondGeneration);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static long[] FriendIds(JsonObject reply, string field) =>
        reply[field]!.AsArray().Select(node => (long)node!["uID"]!).ToArray();

    private static async Task<GameSession> Open(AccountAdministration admin, string label)
    {
        await admin.SelectAsync(await admin.CreateAsync(label));
        return await admin.OpenSelectedGameSessionAsync();
    }

    private static Task<JsonObject> FriendSend(HttpClient client, GameSession session, string request) =>
        Send(client, session.Binding.Token, session.PacketKey, request);
}
