using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Shadowland;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task RecurringChallengeClearsCreditFuturePassAtomicallyAndDoNotRepeatTheirDelta()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3) { Now = DateTimeOffset.Parse("2026-12-16T12:00:00Z") };
        try
        {
            GameSession player;
            string shadowFinish, riftFinish;
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var http = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                player = await Open(admin, "Recurring challenge pass fixture");
                var passes = server.Services.GetRequiredService<PassContent>();
                var war = server.Services.GetRequiredService<WarContent>();
                await admin.ExecuteAsync(player.Binding, (account, _) =>
                {
                    var progress = StoryClearProgress.Project(account);
                    StoryClearProgress.RecordClear(account, progress, passes.FutureUnlockStage, 3);
                    StoryClearProgress.RecordClear(account, progress, war.HiddenStory.UnlockStage, 3);
                    return new JsonObject();
                });

                var shadow = server.Services.GetRequiredService<ShadowlandContent>().Regular[1].Stages[0];
                var shadowStarted = await FriendSend(http, player,
                    $"StartShadowLand?floor=1&step={shadow.Step}&stageID={shadow.Id}&heroIDList={ShadowlandTeam(3)}&cKey=phase54-shadowland");
                shadowFinish = $"FinishShadowLand?floor=1&step={shadow.Step}&stageID={shadow.Id}&gameKey={shadowStarted["gameKey"]}&finishType=1";
                var shadowResult = await FriendSend(http, player, shadowFinish);
                Assert.Equal(10, (int)shadowResult["addFuturePassPoint"]!);
                Assert.Equal(1, (int)shadowResult["slcf"]!);
                Assert.Null((await FriendSend(http, player, shadowFinish + "&cKey=shadow-replay"))["addFuturePassPoint"]);

                var opened = await FriendSend(http, player, "OpenStoryHidden?grade=1&cKey=phase54-rift");
                var room = opened["storyHiddenInfo"]!;
                var roomId = (string)room["hdHash"]!;
                var level = 610001 + (int)room["hdID"]! / 100 * 100;
                var startRift = $"StartStoryHidden?hdHash={roomId}&stageID={level}&heroes=Mw==";
                var riftLost = await FriendSend(http, player, startRift + "&cKey=phase54-rift-lost");
                var finishRift = $"FinishStoryHidden?hdHash={roomId}&stageID={level}";
                var lost = await FriendSend(http, player, finishRift + $"&gameKey={riftLost["gameKey"]}&finished=0");
                Assert.Null(lost["addFuturePassPoint"]);
                Assert.Equal(10, await PassPoints(http, player));

                var riftStarted = await FriendSend(http, player, startRift + "&cKey=phase54-rift-won");
                riftFinish = finishRift + $"&gameKey={riftStarted["gameKey"]}&finished=1";
                var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var db = await dbFactory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("""
                        CREATE TRIGGER phase54_rift_settlement_failure BEFORE UPDATE ON StoryRuns
                        BEGIN SELECT RAISE(ABORT, 'phase54 fixture'); END
                        """);
                await AssertTimelineRejected(http, player, riftFinish);
                Assert.Equal(10, await PassPoints(http, player));
                var pending = await FriendSend(http, player, $"GetStoryHiddenInfo?hdHash={roomId}");
                Assert.Equal(0, (int)pending["storyHiddenInfo"]!["myInfo"]!["clearCnt"]!);
                await using (var db = await dbFactory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER phase54_rift_settlement_failure");
                var rift = await FriendSend(http, player, riftFinish);
                Assert.Equal(12, (int)rift["addFuturePassPoint"]!);
                Assert.Equal(1, (int)rift["storyHiddenInfo"]!["myInfo"]!["clearCnt"]!);
                Assert.NotEmpty(rift["attachedItemList"]!.AsArray());
                var other = await Open(admin, "Other recurring challenge account");
                Assert.Equal(0, await PassPoints(http, other));
                await AssertTimelineRejected(http, other, riftFinish);
            }

            clock.Now = clock.Now.AddDays(1);
            await using var restarted = new WarServer(directory, _ => 0, clock);
            using var resumed = restarted.CreateClient();
            Assert.Null((await FriendSend(resumed, player, riftFinish))["addFuturePassPoint"]);
            Assert.Null((await FriendSend(resumed, player, shadowFinish))["addFuturePassPoint"]);
            Assert.Equal(22, await PassPoints(resumed, player));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static async Task<int> PassPoints(HttpClient client, GameSession session) =>
            (int)(await FriendSend(client, session, "GetFuturePassInfo?"))["futurePassPoint"]!;
    }
}
