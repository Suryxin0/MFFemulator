using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task FriendsCanSendAndReceivePointsOncePerDayWithoutLosingPointsAtTheWalletLimit()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(14);
        const string send = "GiveBuddyPoint?target=-1&cKey=gift";
        try
        {
            GameSession sender, recipient;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var stores = server.Services.GetRequiredService<IGameMasterStore>();
                sender = await Open(admin, "Point sender");
                recipient = await Open(admin, "Point recipient");
                await SetPointBalance(stores, recipient, 1_980);
                await FriendSend(client, sender, $"ReqBuddy?target={recipient.Binding.AccountId}&cKey=invite");
                await FriendSend(client, recipient, $"AcceptBuddy?target={sender.Binding.AccountId}&deny=0&cKey=accept");

                var sent = await FriendSend(client, sender, send);
                Assert.Equal(recipient.Binding.AccountId, (long)Assert.Single(sent["callUpInfo"]!.AsArray())!["uID"]!);
                await FriendSend(client, sender, send.Replace("cKey=gift", "cKey=again"));
                var friends = (await FriendSend(client, recipient, "ListBuddy?"))["buddies"]!.AsArray();
                Assert.Equal(50L, (long)Assert.Single(friends)!["p"]!);
                var request = $"GetBuddyPoint?target={sender.Binding.AccountId}&cKey=receive";
                var received = await FriendSend(client, recipient, request);
                Assert.Equal(2_000, (int)received["friendshipPoint"]!);
                Assert.Equal(20, (int)received["getPt"]!);
                Assert.Empty(received["rtb"]!.AsArray());
                Assert.True(JsonNode.DeepEquals(received, await FriendSend(client, recipient, request)));
                Assert.Equal(30L, (long)Assert.Single((await FriendSend(client, recipient, "ListBuddy?"))["buddies"]!.AsArray())!["p"]!);
            }

            clock.Now = clock.Now.AddSeconds(3);
            await using var restart = new WarServer(directory, clock: clock);
            using var resumed = restart.CreateClient();
            var reopened = restart.Services.GetRequiredService<AccountAdministration>();
            await SetPointBalance(restart.Services.GetRequiredService<IGameMasterStore>(), recipient, 1_950);
            var remaining = await FriendSend(resumed, recipient, "GetBuddyPoint?target=-1&cKey=remaining");
            Assert.Equal(30, (int)remaining["getPt"]!);
            Assert.Equal(1_980, (int)remaining["friendshipPoint"]!);
            Assert.Equal(sender.Binding.AccountId, (long)Assert.Single(remaining["rtb"]!.AsArray())!);
            await FriendSend(resumed, sender, send.Replace("cKey=gift", "cKey=next-day"));
            Assert.Equal(50L, (long)Assert.Single((await FriendSend(resumed, recipient, "ListBuddy?"))["buddies"]!.AsArray())!["p"]!);
            await reopened.ResetAsync(sender.Binding.AccountId);
            Assert.Empty((await FriendSend(resumed, recipient, "ListBuddy?"))["buddies"]!.AsArray());
            Assert.Equal(0, (int)(await FriendSend(resumed, recipient, "GetBuddyPoint?target=-1&cKey=reset"))["getPt"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static Task SetPointBalance(IGameMasterStore store, GameSession session, int amount) =>
        store.ExecuteManagementAsync(session.Binding.AccountId, "friend-points-balance-fixture", (account, _) =>
        {
            var row = account.Progress.Single(entry => entry.Name == "accountInfo");
            var profile = JsonNode.Parse(row.ValueJson)!.AsObject();
            profile["friendshipPoint"] = amount;
            row.ValueJson = profile.ToJsonString();
            return new GameMasterMutation<bool>(true, "");
        });
}
