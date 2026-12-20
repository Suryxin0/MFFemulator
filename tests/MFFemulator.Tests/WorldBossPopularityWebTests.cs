using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task WorldBossPopularityUsesFinishedLocalRunsByBossDifficultyAndRole()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        const string rank = "UsedHeroRank?rankType=3&value1=1&value2=1001&version=0";
        const string assist = "UsedHeroRank?rankType=4&value1=1&value2=1001&version=0";
        try
        {
            GameSession alice, bob;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                alice = await Open(accounts, "Alice rank");
                bob = await Open(accounts, "Bob rank");

                Assert.Empty((await FriendSend(client, alice, rank))["ranks"]!.AsArray());
                await FriendSend(client, alice, "ChangeBossRaidDeck?raidGID=1001&heroGID1=1,3,0&hheroGID1=2,0,0,0,0&cKey=rank-deck");
                await Fight(alice, 101000, "1,3,0", "2,0,0,0,0", "first", finish: true);
                await Fight(bob, 101000, "3,0,0", "1,0,0,0,0", "second", finish: true);
                await Fight(bob, 101000, "1,0,0", "3,0,0,0,0", "active", finish: false);
                await Fight(bob, 102001, "1,0,0", "3,0,0,0,0", "ultimate", finish: true);

                var result = await FriendSend(client, alice, rank);
                Assert.Equal(new[] { 3, 1 }, RowIds(result));
                Assert.Equal(new[] { 66.6m, 33.3m }, result["ranks"]!.AsArray().Select(row => (decimal)row!["rate"]!));
                Assert.Equal(-9_999_999, (int)result["ranks"]![0]!["ud"]!);
                Assert.Equal(1001, (int)result["deckList"]!["raidGID"]!);
                Assert.Equal(1, (int)result["deckList"]!["deckInfo"]![0]!["hSlots"]![0]!);
                var helperList = await FriendSend(client, bob, assist);
                Assert.Equal(new[] { 1, 2 }, RowIds(helperList));
                Assert.Equal(50m, (decimal)helperList["ranks"]![0]!["rate"]!);
                Assert.Empty((await FriendSend(client, bob, rank.Replace("value2=1001", "value2=1002")))["ranks"]!.AsArray());

                async Task Fight(GameSession player, int raid, string team, string helpers, string suffix, bool finish)
                {
                    string EncodeGroups(string groups) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(groups)));
                    var started = await FriendSend(client, player,
                        $"StartWorldBossRaid?rID={raid}&heroes={EncodeGroups(team)}&helper={EncodeGroups(helpers)}&cKey=rank-{suffix}");
                    if (!finish) return;
                    var request = $"FinishWorldBossRaid?gameKey={started["gameKey"]}&finishType=1&cKey=rank-finish-{suffix}";
                    var result = await FriendSend(client, player, request);
                    Assert.True(JsonNode.DeepEquals(result, await FriendSend(client, player, request)));
                }
            }

            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            Assert.Equal(new[] { 3, 1 }, RowIds(await FriendSend(resumed, alice, rank)));
            await restarted.Services.GetRequiredService<AccountAdministration>().ResetAsync(bob.Binding.AccountId);
            var remaining = await FriendSend(resumed, alice, rank);
            Assert.Equal(new[] { 1, 3 }, RowIds(remaining));
            Assert.Equal(new[] { 2 }, RowIds(await FriendSend(resumed, alice, assist)));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static int[] RowIds(JsonObject reply) => reply["ranks"]!.AsArray().Select(row => (int)row!["id"]!).ToArray();
    }
}
