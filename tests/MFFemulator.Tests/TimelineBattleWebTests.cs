using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Timeline;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task TimelineMatchChargesOnceAndCommitsActualWinLossAndItemStateAcrossRestart()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(14);
        const string first = "RenewalMatchingArena?isFree=1&currentDeckNo=1&startIndex=0&cKey=first";
        const string replace = "RenewalMatchingArena?isFree=0&currentDeckNo=1&startIndex=0&cKey=replacement";
        const string start = "RenewalStartArena?currentDeckNo=1&startIndex=0&cKey=first-start";
        try
        {
            GameSession viewer;
            long key;
            long nextOpponent;
            long initialGold;
            SetupTimelineOpponentFixture(directory);
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                viewer = await Open(admin, "Timeline battle player");
                var second = await Open(admin, "Other player without a defense score");
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(viewer.Binding.AccountId,
                    "timeline-gold-fixture", (account, _) =>
                    {
                        account.Balances.Single(row => row.Resource == "gcoin").Amount = 5_000;
                        return new GameMasterMutation<bool>(true, "");
                    });
                initialGold = (await admin.LoadGameAccountAsync(viewer.Binding))!.Balances.Single(row => row.Resource == "gcoin").Amount;
                var offer = await FriendSend(client, viewer, first);
                Assert.Equal(500L, (long)offer["nextPriceQty"]!);
                Assert.Equal(initialGold, (long)offer["ugi"]!["gcoin"]!);
                var id = (long)offer["opponentUID"]!;
                var summary = await FriendSend(client, viewer, $"GetArenaOpponentInfo?opponentUID={id}&summary=0&leagueID=1");
                Assert.NotNull(summary["opponentInfo"]!["hero1"]);
                Assert.Null(summary["opponentInfo"]!["hero1"]!["skill"]);

                var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var db = await dbFactory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("""
                        CREATE TRIGGER timeline_fixture_failure BEFORE INSERT ON HeroGrowthReceipts
                        BEGIN SELECT RAISE(ABORT, 'timeline test failure'); END
                        """);
                await AssertTimelineRejected(client, viewer, replace);
                Assert.Equal(initialGold, (await admin.LoadGameAccountAsync(viewer.Binding))!.Balances.Single(row => row.Resource == "gcoin").Amount);
                await using (var db = await dbFactory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER timeline_fixture_failure");

                var paid = await FriendSend(client, viewer, replace);
                nextOpponent = (long)paid["opponentUID"]!;
                Assert.NotEqual(id, nextOpponent);
                Assert.Equal(600L, (long)paid["nextPriceQty"]!);
                Assert.Equal(initialGold - 500, (long)paid["ugi"]!["gcoin"]!);
                Assert.True(JsonNode.DeepEquals(paid, await FriendSend(client, viewer, replace)));
                var opened = await FriendSend(client, viewer, start);
                key = (long)opened["gameKey"]!;
                Assert.True(JsonNode.DeepEquals(paid["opponent"], opened["opponent"]));
                Assert.Equal(key, (long)(await FriendSend(client, viewer, start.Replace("first-start", "retry-start")))["gameKey"]!);
                await AssertTimelineRejected(client, second,
                    $"RenewalFinishArena?gameKey={key}&gameResult=1&isAllKill=1&cKey=other");
                await admin.SelectAsync(viewer.Binding.AccountId);
            }

            await using var restarted = new WarServer(directory, _ => 0, clock);
            using var resumed = restarted.CreateClient();
            var session = await restarted.Services.GetRequiredService<AccountAdministration>().OpenSelectedGameSessionAsync();
            Assert.Equal(key, (long)(await FriendSend(resumed, session, start))["gameKey"]!);
            var won = $"RenewalFinishArena?gameKey={key}&gameResult=1&isAllKill=1&cKey=finish";
            var finish = await FriendSend(resumed, session, won);
            Assert.Equal(1030, (int)finish["currentArenaPoint"]!);
            Assert.Equal(30, (int)finish["addArenaPoint"]!);
            Assert.Equal(4, (int)finish["arenaLife"]!);
            Assert.Equal(210, (int)Assert.Single(finish["attachedItemList"]!.AsArray())!["qty"]!);
            Assert.Equal(210L, (long)Assert.Single(finish["updateItemList"]!.AsArray())!["qty"]!);
            Assert.True(JsonNode.DeepEquals(finish, await FriendSend(resumed, session, won.Replace("finish", "retry"))));

            var newMatch = await FriendSend(resumed, session, first.Replace("cKey=first", "cKey=second"));
            Assert.NotEqual(nextOpponent, (long)newMatch["opponentUID"]!);
            var secondKey = (long)(await FriendSend(resumed, session, start.Replace("first-start", "second-start")))["gameKey"]!;
            var loss = await FriendSend(resumed, session, $"RenewalFinishArena?gameKey={secondKey}&gameResult=2&isAllKill=0&cKey=loss");
            Assert.Equal(1010, (int)loss["currentArenaPoint"]!);
            Assert.Equal(0, (int)loss["winStreak"]!);
            Assert.Equal(160, (int)Assert.Single(loss["attachedItemList"]!.AsArray())!["qty"]!);
            var late = await FriendSend(resumed, session, won);
            Assert.Equal(1010, (int)late["currentArenaPoint"]!);
            Assert.Equal(370L, (long)Assert.Single(late["updateItemList"]!.AsArray())!["qty"]!);
            var achievements = (await FriendSend(resumed, session, "GetAchievementList?"))["achievement"]!.AsArray();
            var oneWin = Assert.Single(achievements, row => (int?)row?["achID"] == 30470)!;
            var streak = Assert.Single(achievements, row => (int?)row?["achID"] == 33320)!;
            Assert.Equal(1, (int)oneWin["state"]!);
            Assert.Equal(1, (int)streak["acc"]!);
            var achievementReward = await FriendSend(resumed, session, "GetAchievementReward?achievementID=30470&cKey=first-arena-win");
            Assert.Equal(30470, (int)achievementReward["completeAchievementID"]!);
            var ranked = await FriendSend(resumed, session, "GetArenaRankList?leagueID=1&page=1&prevWeek=0");
            Assert.Equal(new[] { viewer.Binding.AccountId }, FriendIds(ranked, "ranklist"));
            Assert.Equal(2, (await FriendSend(resumed, session, "GetArenaHistory?"))["normalHistory"]!.AsArray().Count);

            clock.Now = clock.Now.AddSeconds(3);
            var newDay = (await FriendSend(resumed, session, "GetArenaInfo?"))["arenaInfo"]!;
            Assert.Equal(5, (int)newDay["arenaLife"]!);
            Assert.Equal(0, (int)newDay["dailyRewardCnt"]!);
            Assert.Equal(1010, (int)newDay["arenaPoint"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task TimelineRefillAndWeeklyPrizesReplayWithoutChargingOrSendingTwice()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(0) { Now = new(2026, 12, 25, 0, 30, 0, TimeSpan.Zero) };
        try
        {
            SetupTimelineOpponentFixture(directory);
            GameSession player;
            const string refill = "RechargeArenaKey?type=0&cKey=refill";
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                player = await Open(admin, "Timeline week fixture");
                await SeedTimeline(server.Services.GetRequiredService<IGameMasterStore>(), player, 1, 2090, (account, data) =>
                {
                    data["arenaInfo"]!["arenaLife"] = 0;
                    account.Balances.Single(row => row.Resource == "gcashFree").Amount = 500;
                });
                var purchase = await FriendSend(client, player, refill);
                Assert.Equal(5, (int)purchase["arenaLife"]!);
                Assert.Equal(1, (int)purchase["dailyRechargeCnt"]!);
                Assert.Equal(375, (int)purchase["ugi"]!["gcashFree"]!);
                Assert.True(JsonNode.DeepEquals(purchase, await FriendSend(client, player, refill)));
                await AssertTimelineRejected(client, player, refill.Replace("cKey=refill", "cKey=new"));

                await FriendSend(client, player, "RenewalMatchingArena?isFree=1&currentDeckNo=1&startIndex=0&cKey=match");
                var started = await FriendSend(client, player, "RenewalStartArena?currentDeckNo=1&startIndex=0&cKey=start");
                var key = (long)started["gameKey"]!;
                await FriendSend(client, player, $"RenewalFinishArena?gameKey={key}&gameResult=1&isAllKill=0&cKey=finish");
                Assert.Empty(TimelinePrizeMail(await FriendSend(client, player, "GetMailList?")));
                clock.Now = clock.Now.AddMinutes(31);
                var mail = TimelinePrizeMail(await FriendSend(client, player, "GetMailList?"));
                Assert.NotEmpty(mail);
                var lobby = await FriendSend(client, player, "GetArenaInfo?isArenaReset=1");
                Assert.Equal(2, (int)lobby["arenaInfo"]!["leagueID"]!);
                Assert.Equal(1000, (int)lobby["arenaInfo"]!["arenaPoint"]!);
                Assert.Equal(2115, (int)lobby["arenaRank"]!["prevArenaPoint"]!);
                Assert.Equal(1, (int)lobby["arenaRank"]!["prevRank"]!);
            }

            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            var prizes = TimelinePrizeMail(await FriendSend(resumed, player, "GetMailList?"));
            Assert.NotEmpty(prizes);
            Assert.Equal(prizes, TimelinePrizeMail(await FriendSend(resumed, player, "GetMailList?")));
            var oldBoard = await FriendSend(resumed, player, "GetArenaRankList?leagueID=1&page=1&prevWeek=1");
            Assert.Equal(new[] { player.Binding.AccountId }, FriendIds(oldBoard, "ranklist"));
            Assert.Equal(375, (int)(await FriendSend(resumed, player, refill))["ugi"]!["gcashFree"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static long[] TimelinePrizeMail(JsonObject mailbox) => mailbox["mailList"]!.AsArray()
        .Where(row => (int?)row?["sType"] == 12).Select(row => (long)row!["no"]!).ToArray();

    private static void SetupTimelineOpponentFixture(string directory)
    {
        Directory.CreateDirectory(directory);
        var content = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "timeline-content.json")))!;
        var rows = new JsonArray();
        for (var order = 1; order <= 2; order++)
        {
            var snapshot = new JsonObject();
            for (var slot = 1; slot <= 3; slot++)
                snapshot[$"hero{slot}"] = new JsonObject { ["id"] = 1000000 + slot, ["skill"] = new JsonArray(10) };
            rows.Add(new JsonObject { ["id"] = TimelineOpponentCatalog.FirstOfflineOpponentId + order,
                ["leagueId"] = 1, ["arenaPoint"] = 1000 + order, ["snapshot"] = snapshot });
        }
        File.WriteAllText(Path.Combine(directory, TimelineOpponentCatalog.FileName), new JsonObject
        {
            ["schemaVersion"] = 1, ["sourceClientVersion"] = "fixture", ["targetClientVersion"] = content["sourceVersion"]!.DeepClone(),
            ["targetBundleSha256"] = content["bundleSha256"]!.DeepClone(), ["opponents"] = rows,
        }.ToJsonString());
    }

    private static async Task AssertTimelineRejected(HttpClient client, GameSession session, string request)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Codec.WriteRequest(request, session.PacketKey, session.Binding.Token)), "bin");
        using var response = await client.PostAsync("/NM/FF", form);
        if (!response.IsSuccessStatusCode) return;
        var packet = JsonNode.Parse(Codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), session.PacketKey, false))!;
        Assert.NotEqual(0, (int)packet["err"]!);
    }
}
