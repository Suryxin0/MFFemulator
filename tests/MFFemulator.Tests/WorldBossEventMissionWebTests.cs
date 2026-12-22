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
    public async Task WorldBossEventMissionsCountUltimateWinsAcrossDaysAndPayBaseRewardsOnce()
    {
        const int eventNo = 9652;
        const int loginMission = 35123160;
        const int firstWinMission = 35123170;
        const int nextWinMission = 35123180;
        var clock = new BattleClock(3);
        var directory = TemporaryDirectory();
        var claimLogin = WorldBossMissionClaim(loginMission.ToString(), "event-raid-login");
        var claimWins = WorldBossMissionClaim($"{firstWinMission},{nextWinMission}", "event-raid-claim");

        try
        {
            string token, key, firstWinRequest;
            JsonObject firstWinResult;
            long materialTotal;
            await using (var server = new WarServer(directory, draw: count => count - 1, clock: clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var login = await Send(client, token, key, "Login?");
                Assert.Contains(login["events"]!.AsArray(), row => (int?)row?["eventNo"] == eventNo);
                Assert.Contains(login["achievementList"]!["progressList"]!.AsArray(),
                    row => (int?)row?["achID"] == loginMission && (int?)row?["state"] == 1);
                var first = await Send(client, token, key, claimLogin);
                Assert.Equal(loginMission, (int)Assert.Single(first["completeAchievementIDList"]!.AsArray())!);
                var gold = Assert.Single(first["attachedItemList"]!.AsArray())!;
                Assert.Equal(3, (int)gold["type"]!);
                Assert.Equal(3_000_000, (int)gold["qty"]!);
                Assert.Equal((long)login["ugi"]!["gcoin"]! + 3_000_000, (long)first["ugi"]!["gcoin"]!);

                var group = (int)login["heroList"]![0]!["gid"]!;
                var team = WorldBossEventEncode($"{group},0,0");
                async Task<(string Request, JsonObject Result)> Finish(int stage, int finish, string attempt, bool challenge = false)
                {
                    var mode = challenge ? "&challengeMode=1" : "";
                    var start = await Send(client, token, key,
                        $"StartWorldBossRaid?rID={stage}&heroes={team}&helper=&cKey=event-start-{attempt}{mode}");
                    var request = $"FinishWorldBossRaid?gameKey={start["gameKey"]}&finishType={finish}&cKey=event-finish-{attempt}";
                    return (request, await Send(client, token, key, request));
                }

                var (_, normal) = await Finish(101000, 1, "normal");
                Assert.Null(EventWinRow(normal, firstWinMission));
                var (_, loss) = await Finish(102001, 2, "lost-ultimate");
                Assert.Null(EventWinRow(loss, firstWinMission));
                var (_, challenge) = await Finish(102001, 1, "challenge", challenge: true);
                Assert.Null(EventWinRow(challenge, firstWinMission));
                (firstWinRequest, firstWinResult) = await Finish(102001, 1, "won-ultimate-1");
                Assert.Equal(1, (int)EventWinRow(firstWinResult, firstWinMission)!["acc"]!);
                await Send(client, token, key, firstWinRequest);
                clock.Now = clock.Now.AddDays(1);
                for (var i = 2; i <= 6; i++)
                {
                    var (_, current) = await Finish(102001, 1, $"won-ultimate-{i}");
                    Assert.Equal(i, (int)EventWinRow(current, nextWinMission)!["acc"]!);
                    if (i <= 5)
                        Assert.Equal(i, (int)EventWinRow(current, firstWinMission)!["acc"]!);
                }
                var (_, exhausted) = await Finish(102001, 1, "won-ultimate-after-cap");
                Assert.Null(EventWinRow(exhausted, nextWinMission));

                var beforeClaim = await Send(client, token, key, "Login?");
                var inventory = beforeClaim["inventory"]!.AsArray();
                var previousTotal = inventory.SingleOrDefault(row => (int?)row?["id"] == 1070001)?["qty"]?.GetValue<long>() ?? 0;
                var batch = await Send(client, token, key, claimWins);
                Assert.Equal(firstWinMission, (int)Assert.Single(batch["completeAchievementIDList"]!.AsArray())!);
                var reward = Assert.Single(batch["attachedItemList"]!.AsArray())!;
                Assert.Equal(1070001, (int)reward["value"]!);
                Assert.Equal(300, (int)reward["qty"]!);
                materialTotal = previousTotal + 300;
                Assert.Equal(materialTotal, (long)Assert.Single(batch["updateItemList"]!.AsArray(),
                    row => (int?)row?["id"] == 1070001)!["qty"]!);
                var replay = await Send(client, token, key, claimWins);
                Assert.True(JsonNode.DeepEquals(batch["attachedItemList"], replay["attachedItemList"]));
                Assert.True(JsonNode.DeepEquals(batch["completeAchievementIDList"], replay["completeAchievementIDList"]));
                var differentRequest = await Send(client, token, key, claimWins.Replace("event-raid-claim", "event-raid-new"));
                Assert.Empty(differentRequest["completeAchievementIDList"]!.AsArray());
            }

            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var login = await Send(client, token, key, "Login?");
                Assert.Equal(materialTotal, (long)Assert.Single(login["inventory"]!.AsArray(),
                    row => (int?)row?["id"] == 1070001)!["qty"]!);
                var progress = login["achievementList"]!["progressList"]!.AsArray();
                Assert.Contains(progress, row => (int?)row?["achID"] == loginMission && (int?)row?["state"] == 2);
                Assert.Contains(progress, row => (int?)row?["achID"] == firstWinMission && (int?)row?["state"] == 2);
                Assert.DoesNotContain(progress, row => (int?)row?["achID"] == nextWinMission && (int?)row?["state"] == 2);

                var admin = server.Services.GetRequiredService<IAccountAdministration>();
                var otherId = await admin.CreateAsync("Second world boss event profile");
                await admin.SelectAsync(otherId);
                var other = await server.Services.GetRequiredService<AccountAdministration>().OpenSelectedGameSessionAsync();
                var otherLogin = await Send(client, other.Binding.Token, other.PacketKey, "Login?");
                Assert.DoesNotContain(otherLogin["achievementList"]!["progressList"]!.AsArray(),
                    row => (int?)row?["achID"] == firstWinMission && (int?)row?["state"] == 2);

                clock.Now = DateTimeOffset.FromUnixTimeSeconds(1797951600);
                var expired = await Send(client, token, key, "Login?");
                Assert.DoesNotContain(expired["events"]!.AsArray(), row => (int?)row?["eventNo"] == eventNo);
                var replay = await Send(client, token, key, firstWinRequest);
                Assert.Null(EventWinRow(replay, firstWinMission));
                Assert.Null(EventWinRow(replay, nextWinMission));
                Assert.True(JsonNode.DeepEquals(firstWinResult["playRaidCnt"], replay["playRaidCnt"]));
                Assert.NotNull(firstWinResult["rewardList"]);
                Assert.True(JsonNode.DeepEquals(firstWinResult["rewardList"], replay["rewardList"]));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task WorldBossEventMissionSelectorRewardsReachMailboxAndCanBeUsed()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory, clock: new BattleClock(3));
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            var session = await admin.OpenSelectedGameSessionAsync();
            // Stage the two late milestones in an isolated account; the battle fixture exercises real progress.
            await admin.ExecuteAsync(session.Binding, (account, _) =>
            {
                account.Progress.Add(new AccountProgress
                {
                    AccountId = account.Id,
                    Name = "timedActivityProgress",
                    ValueJson = """
                        {"9652:1796137200":{"35123250":{"achID":35123250,"acc":45,"state":1},
                        "35123300":{"achID":35123300,"acc":70,"state":1}}}
                        """,
                });
                return new JsonObject();
            });

            var request = WorldBossMissionClaim("35123250,35123300", "event-raid-selector");
            var claim = await Send(client, token, key, request);
            Assert.Equal(new[] { 35123250, 35123300 }, claim["completeAchievementIDList"]!.AsArray().Select(id => (int)id!));
            Assert.Equal(1, (int)claim["isSendMail"]!);
            Assert.All(claim["attachedItemList"]!.AsArray(), row => Assert.Equal(307, (int)row!["type"]!));
            await Send(client, token, key, request);

            var mailbox = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
            var selectors = server.Services.GetRequiredService<MailboxContent>().Selectors;
            foreach (var pool in new[] { 2258, 2340 })
            {
                var mail = Assert.Single(mailbox, row => (int?)row?["aID"] == pool)!;
                Assert.Equal(11, (int)mail["sType"]!);
                Assert.Equal(307, (int)mail["aType"]!);
                var item = selectors[pool][0];
                var pick = await Send(client, token, key,
                    $"AcquireMailItem?mailNo={mail["no"]}&pickItemID={item.Value}&chosenType=1&cKey=select-raid-{pool}");
                var award = Assert.Single(pick["attachList"]!.AsArray())!;
                Assert.Equal(item.Value, (int)award["value"]!);
                Assert.Equal(item.Quantity, (int)award["qty"]!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static string WorldBossMissionClaim(string ids, string request) =>
        $"GetWorldBossEventMissionReward?eNo=9652&achieveID={WorldBossEventEncode(ids)}&cKey={request}";

    private static string WorldBossEventEncode(string value) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(value)));

    private static JsonObject? EventWinRow(JsonObject reply, int id) =>
        (reply["achievement"] as JsonArray)?.OfType<JsonObject>().SingleOrDefault(row => (int?)row["achID"] == id);
}
