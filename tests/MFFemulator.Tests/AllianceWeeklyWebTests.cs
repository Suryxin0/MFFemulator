using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Theory]
    [InlineData(2_419_199, 1, 28)]
    [InlineData(2_419_200, 2, 1)]
    [InlineData(4_838_400, 3, 1)]
    [InlineData(7_257_600, 1, 1)]
    public void AllianceGroupRotationUsesTheObservedStart(long offset, int group, int chapter)
    {
        var calendar = AllianceBattleCalendar.At(1_788_447_600 + offset);
        Assert.Equal(group, calendar.Group);
        Assert.Equal(chapter, calendar.Chapter);
    }

    [Fact]
    public async Task AllianceWeeklyRanksKeepPriorAllianceScoresAndMailEachPrizeOnce()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3) { Now = new(2026, 9, 13, 4, 14, 55, TimeSpan.Zero) };
        GameSession first, second, traveler;
        long firstGuild, secondGuild;
        try
        {
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                first = await Open(admin, "First alliance leader");
                second = await Open(admin, "Second alliance leader");
                traveler = await Open(admin, "Alliance traveler");
                firstGuild = await CreateWeeklyAllianceAsync(client, first, "First");
                secondGuild = await CreateWeeklyAllianceAsync(client, second, "Second");
                await JoinWeeklyAllianceAsync(client, traveler, first, firstGuild);
                await PlayAsync(first, firstGuild, AllianceBattleMode.Relay, 200, "first");
                await PlayAsync(first, firstGuild, AllianceBattleMode.RelayRetry, 100, "first-retry");
                await PlayAsync(traveler, firstGuild, AllianceBattleMode.Relay, 500, "traveler-first");
                await PlayAsync(second, secondGuild, AllianceBattleMode.Relay, 700, "second");
                await Request(traveler, $"WithdrawAlliance?guID={firstGuild}&cKey=leave");
                await JoinWeeklyAllianceAsync(client, traveler, second, secondGuild);
                await PlayAsync(traveler, secondGuild, AllianceBattleMode.Relay, 175, "traveler-second");
                clock.Now = clock.Now.AddDays(1);
                await PlayAsync(first, firstGuild, AllianceBattleMode.Normal, 50, "first-normal");
                var last = await PlayAsync(first, firstGuild, AllianceBattleMode.Extreme, 125, "first-extreme");
                Assert.Equal(875, (long?)last["pgld"]?["gwPt"]);

                var lobby = await Request(first, "EnterAlliancePveLobby?");
                var page = await Request(second, "GetAlliancePveRankByPage?page=1");
                Assert.True(JsonNode.DeepEquals(lobby["gwRank"], page["gwRank"]));
                Assert.Equal(2, (int?)page["gwJoinCnt"]);
                var ranks = page["gwRank"]!.AsArray();
                Assert.Equal(new[] { firstGuild, secondGuild }, ranks.Select(row => (long)row!["guID"]!));
                Assert.All(ranks, row => Assert.Equal(875, (long?)row?["gwPt"]));
                Assert.Equal(PlayerProfile.EncodeNickname($"Agent{traveler.Binding.AccountId}"), (string?)lobby["pgld"]?["gwCurMvp"]);
                Assert.Equal(375, (long?)Assert.Single(lobby["mems"]!.AsArray())?["gwPt"]);
                Assert.Empty((await Request(first, "GetAlliancePveRankByPage?page=2"))["gwRank"]!.AsArray());
                Assert.Empty(WeeklyPrizes(await Request(first, "GetMailList?")));

                var contexts = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using var db = await contexts.CreateDbContextAsync();
                clock.Now = new(2026, 9, 18, 0, 59, 59, TimeSpan.Zero);
                var late = await Request(second, $"StartAlliancePve?aId={secondGuild}&ty=0&heroGroupIDList={AllianceText("3")}&cKey=late");
                clock.Now = clock.Now.AddSeconds(1);

                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER FailWeeklyClose BEFORE INSERT ON AllianceBattleWeeks
                    BEGIN SELECT RAISE(ABORT, 'weekly transaction test'); END;
                    """);
                var service = server.Services.GetRequiredService<AllianceBattleService>();
                await Assert.ThrowsAsync<DbUpdateException>(() =>
                    service.WeeklyAsync(first.Binding, (_, _, weekly, _) => weekly, default));
                Assert.Empty(await db.AllianceBattleWeeks.ToArrayAsync());
                Assert.DoesNotContain(MailboxService.List((await admin.LoadGameAccountAsync(first.Binding))!, clock.Now.ToUnixTimeSeconds()),
                    row => (int?)row?["sType"] == 150);
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailWeeklyClose");

                var firstMail = WeeklyPrizes(await Request(first, "GetMailList?"));
                Assert.Equal(4, firstMail.Length);
                Assert.Contains(firstMail, row => (int?)row?["aType"] == 307 && (int?)row?["aID"] == 2196);
                var secondMail = WeeklyPrizes(await Request(second, "GetMailList?"));
                Assert.Equal(4, secondMail.Length);
                Assert.Contains(secondMail, row => (int?)row?["aQty"] == 1_000_000);
                var travelerMail = WeeklyPrizes(await Request(traveler, "GetMailList?"));
                Assert.Equal(5, travelerMail.Length);
                Assert.Contains(travelerMail, row => (int?)row?["aType"] == 4 && (int?)row?["aQty"] == 5_500);

                var afterClose = await Request(first, "EnterAlliancePveLobby?");
                Assert.Empty(afterClose["gwRank"]!.AsArray());
                Assert.Equal(PlayerProfile.EncodeNickname($"Agent{traveler.Binding.AccountId}"), (string?)afterClose["pgld"]?["gwBefMvp"]);
                await FinishAsync(second, secondGuild, AllianceBattleMode.Normal, 300, late);
                var current = Assert.Single((await Request(second, "GetAlliancePveRankByPage?page=1"))["gwRank"]!.AsArray());
                Assert.Equal(300, (long?)current?["gwPt"]);
                Assert.Equal(875, JsonSerializer.Deserialize<AllianceWeekStanding[]>(
                    (await db.AllianceBattleWeeks.SingleAsync()).StandingsJson)![0].Score);

                Task<JsonObject> Request(GameSession session, string request) =>
                    Send(client, session.Binding.Token, session.PacketKey, request);

                async Task<JsonObject> PlayAsync(GameSession session, long guild, AllianceBattleMode mode, long score, string key)
                {
                    var start = await Request(session,
                        $"StartAlliancePve?aId={guild}&ty={(int)mode}&heroGroupIDList={AllianceText("3")}&cKey={key}");
                    return await FinishAsync(session, guild, mode, score, start);
                }

                async Task<JsonObject> FinishAsync(GameSession session, long guild, AllianceBattleMode mode, long score, JsonObject start)
                {
                    var request = $"FinishAlliancePve?aId={guild}&ty={(int)mode}&stageID={start["stageID"]}" +
                        $"&gameKey={start["gameKey"]}&cs={score}&teamBuffPreset=1";
                    var finished = await Request(session, request);
                    Assert.True(JsonNode.DeepEquals(finished, await Request(session, request)));
                    return finished;
                }
            }

            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var mail = await Send(client, traveler.Binding.Token, traveler.PacketKey, "GetMailList?");
                Assert.Equal(5, WeeklyPrizes(mail).Length);
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                await admin.ResetAsync(traveler.Binding.AccountId);
                await admin.SelectAsync(traveler.Binding.AccountId);
                var reset = await admin.OpenSelectedGameSessionAsync();
                Assert.Empty(WeeklyPrizes(await Send(client, reset.Binding.Token, reset.PacketKey, "GetMailList?")));
                var lobby = await Send(client, first.Binding.Token, first.PacketKey, "EnterAlliancePveLobby?");
                Assert.Equal(PlayerProfile.EncodeNickname($"Agent{traveler.Binding.AccountId}"), (string?)lobby["pgld"]?["gwBefMvp"]);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static JsonNode?[] WeeklyPrizes(JsonObject mail) =>
        mail["mailList"]!.AsArray().Where(row => (int?)row?["sType"] == 150).ToArray();

    [Fact]
    public async Task AllianceDeferredRewardsAreMailedOnceWithoutRewritingOldBattleReceipts()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        const int recoveredPool = 13332;
        const string pending = "allianceAttendancePendingRewards";
        try
        {
            await using var server = new WarServer(directory, clock: clock);
            using var client = server.CreateClient();
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            var player = await Open(admin, "Approved deferred Alliance pool");
            var peer = await Open(admin, "Independent Alliance account");
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(player.Binding.AccountId,
                "test-alliance-deferred-history", (account, _) =>
                {
                    account.Progress.Add(new AccountProgress
                    {
                        Name = pending, ValueJson = """[{"type":300,"value":13332,"qty":1,"fixtureTag":true},{"type":300,"value":0,"qty":1}]""",
                    });
                    return new GameMasterMutation<bool>(true, "");
                });
            var contexts = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using var db = await contexts.CreateDbContextAsync();
            db.StoryRuns.Add(new StoryRun
            {
                AccountId = player.Binding.AccountId, Generation = player.Binding.Generation, StageId = 740101, GameKey = "fixture",
                ValueJson = """
                    {"allianceBattleRun":{"AllianceId":0},"finish":{"saved":1},"earnedPendingRewardDefinitions":[{"Type":300,"Value":13332,"Quantity":1,"Tag":"original"}]}
                    """,
            });
            await db.SaveChangesAsync();
            var mail = await FriendSend(client, player, "GetMailList?");
            Assert.Equal(2, mail["mailList"]!.AsArray().Count(row => (int?)row?["aID"] == recoveredPool));
            Assert.Equal(2, (await FriendSend(client, player, "GetMailList?"))["mailList"]!.AsArray()
                .Count(row => (int?)row?["aID"] == recoveredPool));
            Assert.DoesNotContain((await FriendSend(client, peer, "GetMailList?"))["mailList"]!.AsArray(),
                row => (int?)row?["aID"] == recoveredPool);
            var recovered = JsonNode.Parse((await db.StoryRuns.AsNoTracking().SingleAsync()).ValueJson)!;
            Assert.Equal(1, (int?)recovered["finish"]?["saved"]);
            Assert.Equal("original", (string?)recovered["earnedPendingRewardDefinitions"]?[0]?["Tag"]);
            Assert.NotNull(recovered["earnedPendingRewardDefinitions"]?[0]?["localDeliveredAt"]);
            var current = (await admin.LoadGameAccountAsync(player.Binding))!;
            var history = JsonNode.Parse(current.Progress.Single(row => row.Name == pending).ValueJson)!;
            Assert.True((bool?)history[0]?["fixtureTag"]);
            Assert.NotNull(history[0]?["localDeliveredAt"]);
            Assert.Null(history[1]?["localDeliveredAt"]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static async Task<long> CreateWeeklyAllianceAsync(HttpClient client, GameSession leader, string name) =>
        (long)(await Send(client, leader.Binding.Token, leader.PacketKey,
            $"CreateAlliance?country=cn&guildName={AllianceText(name)}&cKey=create"))["guID"]!;

    private static async Task JoinWeeklyAllianceAsync(HttpClient client, GameSession member, GameSession leader, long guild)
    {
        await Send(client, member.Binding.Token, member.PacketKey, $"JoinAlliance?guID={guild}&cKey=join");
        var result = await Send(client, leader.Binding.Token, leader.PacketKey,
            $"DecideAllianceReqJoin?guID={guild}&id=1&targetID={member.Binding.AccountId}&decide=1&cKey=accept");
        Assert.Equal(2, (int?)result["cMemCnt"]);
    }
}
