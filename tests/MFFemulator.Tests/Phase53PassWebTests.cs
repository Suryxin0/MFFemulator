using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task FuturePassUsesObservedSeasonAndPointOffersAndKeepsClaimsAcrossRestart()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-16T12:00:00Z"));
        const string legendary = "BuyGoods?goodsID=30702&cKey=future-legendary";
        const string first = "GetFuturePassReward?step=1&cKey=future-first";
        long goldAfter;
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var rules = server.Services.GetRequiredService<PassContent>();
            await PreparePassAccount(accounts, session, rules);
            var details = (await Send(http, session, "GetFuturePassInfo"))["desc"]!;
            Assert.Equal(66, (int)details["futurePassSeason"]!);
            Assert.Equal(1797519600L, (long)details["operateInfo"]!["endTime"]!);
            Assert.Equal(0, (int)details["dailyReward"]!);
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "futurePassInfo", ValueJson = """
                    {"futurePassSeason":66,"startTime":1794970800,"endTime":1797519600,"dailyReward":1,"legacyExtension":17}
                    """ });
                return new JsonObject();
            });

            var paid = (await Send(http, session, legendary))["desc"]!;
            Assert.Equal(11036, (int)Assert.Single(paid["newTermService"]!.AsArray())!["newAbilityID"]!);
            Assert.Equal(4001, ShopPoints.Balance(await Read(accounts, session)));
            var mythic = (await Send(http, session, "BuyGoods?goodsID=30703&cKey=future-mythic"))["desc"]!;
            Assert.Equal(11037, (int)Assert.Single(mythic["newTermService"]!.AsArray())!["newAbilityID"]!);
            await Send(http, session, legendary);
            Assert.Equal(2002, ShopPoints.Balance(await Read(accounts, session)));

            var quiz = server.Services.GetRequiredService<SessionActivityContent>();
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                StoryClearProgress.RecordClear(account, StoryClearProgress.Project(account), quiz.QuizUnlockStage, 3);
                return new JsonObject();
            });
            var questions = (await Send(http, session, "StartQuiz"))["desc"]!["mql"]!.AsArray();
            var question = (int)questions[0]!["mqid"]!;
            var answer = $"GetQuizReward?quizID={question}&answer={quiz.Quiz[question].Answer}&cKey=pass-quiz";
            await Send(http, session, answer);
            await Send(http, session, answer);
            Assert.Equal(10, (int)(await Send(http, session, "GetFuturePassInfo"))["desc"]!["futurePassPoint"]!);

            var initial = (await Read(accounts, session)).Balances.Single(row => row.Resource == "gcoin").Amount;
            var claimed = (await Send(http, session, first))["desc"]!;
            Assert.Equal(3, claimed["attachedItemList"]!.AsArray().Count);
            Assert.Equal(initial + 300_000, (long)claimed["ugi"]!["gcoin"]!);
            Assert.All(claimed["rewardInfo"]!.AsArray(), row => Assert.Equal(1, (int)row!["rewardList"]![0]!));
            Assert.Empty((await Send(http, session, first + "-new"))["desc"]!["attachedItemList"]!.AsArray());

            const string buySteps = "BuyFuturePassStep?targetStep=5&cKey=future-levels";
            var raised = (await Send(http, session, buySteps))["desc"]!;
            Assert.Equal(5, (int)raised["futurePassStep"]!);
            Assert.Equal(8500, (long)raised["ugi"]!["gcashFree"]!);
            Assert.Equal(5, (int)(await Send(http, session, first))["desc"]!["futurePassStep"]!);
            await Send(http, session, buySteps);
            const string all = "GetFuturePassRewardAll?cKey=future-all";
            var batched = (await Send(http, session, all))["desc"]!;
            goldAfter = (long)batched["ugi"]!["gcoin"]!;
            Assert.Contains(batched["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == 16084);
            var mail = Assert.Single((await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray(),
                row => (int?)row?["aID"] == 16084)!;
            var pick = server.Services.GetRequiredService<MailboxContent>().Selectors[16084][0];
            await Send(http, session, $"AcquireMailItem?mailNo={mail["no"]}&pickItemID={pick.Value}&chosenType=1&cKey=future-pick");
            await Send(http, session, all);
            Assert.DoesNotContain((await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray(),
                row => (int?)row?["aID"] == 16084);
        }
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var login = (await Send(http, session, "Login"))["desc"]!;
            Assert.Equal(5, (int)login["futurePassInfo"]!["futurePassStep"]!);
            Assert.Equal(1, (int)login["futurePassInfo"]!["dailyReward"]!);
            Assert.Equal(17, (int)login["futurePassInfo"]!["legacyExtension"]!);
            Assert.Equal(goldAfter, (long)login["ugi"]!["gcoin"]!);
            clock.Now = DateTimeOffset.Parse("2026-12-18T12:00:00Z");
            var closed = (await Send(http, session, "GetFuturePassInfo"))["desc"]!;
            Assert.Equal(66, (int)closed["futurePassSeason"]!);
            Assert.Equal(5, (int)closed["futurePassStep"]!);
            Assert.Equal(3, closed["rewardInfo"]!.AsArray().Count);
            Assert.Equal(1797519600L, (long)closed["endTime"]!);
        }
    }

    [Fact]
    public async Task WeeklyPassRollsDailyMissionsThroughIsolatedSaveWithAtomicStepClaims()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-16T12:00:00Z"));
        const string purchase = "BuyGoods?goodsID=590002&cKey=weekly-premium";
        var missions = "GetWeeklyPassAchievementReward?achieveID=" + Encode("57750210,57750220,57750240,") + "&cKey=weekly-missions";
        var step = "GetWeeklyPassStepReward?step=" + Encode("1,2,") + "&cKey=weekly-step";
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var rules = server.Services.GetRequiredService<PassContent>();
            await PreparePassAccount(accounts, session, rules);
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "userWeeklyPassInfo",
                    ValueJson = """{"passID":10201,"passEndTime":1797778800,"passPoint":0,"normalRewardStep":[1],"testUnknown":17}""" });
                return new JsonObject();
            });
            var weekly = (await Send(http, session, "GetWeeklyPassInfo"))["desc"]!;
            Assert.Equal(5, weekly["achievement"]!.AsArray().Count);
            Assert.Equal(17, (int)weekly["userWeeklyPassInfo"]!["testUnknown"]!);

            var paid = (await Send(http, session, purchase))["desc"]!;
            Assert.Equal(1797778800L, (long)Assert.Single(paid["newTermService"]!.AsArray())!["newAbilityExpireTime"]!);
            Assert.Equal(4201, ShopPoints.Balance(await Read(accounts, session)));
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                CurrencyChanges.Spend(account, "gcoin", 500_000);
                DailyAchievementEvents.Record(account, DailyAchievementActivity.LegendWorldBossCleared);
                DailyAchievementEvents.Record(account, DailyAchievementActivity.Iso8Equipped);
                return new JsonObject();
            });
            var claimed = (await Send(http, session, missions))["desc"]!;
            Assert.Equal(110, (int)claimed["addPoint"]!);
            Assert.Equal(110, (int)claimed["userWeeklyPassInfo"]!["passPoint"]!);
            Assert.Equal(3, claimed["completeAchievementIDList"]!.AsArray().Count);
            Assert.Equal(110, (int)(await Send(http, session, missions))["desc"]!["userWeeklyPassInfo"]!["passPoint"]!);
            Assert.Empty((await Send(http, session, missions + "-new"))["desc"]!["completeAchievementIDList"]!.AsArray());

            var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER weekly_pass_test_failure BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'fixture'); END
                    """);
            var before = (await Read(accounts, session)).Balances.Single(row => row.Resource == "gcashFree").Amount;
            await Send(http, session, step, HttpStatusCode.BadRequest);
            Assert.Equal(before, (await Read(accounts, session)).Balances.Single(row => row.Resource == "gcashFree").Amount);
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER weekly_pass_test_failure");
            var reward = (await Send(http, session, step))["desc"]!;
            Assert.Equal(before + 300, (long)reward["ugi"]!["gcashFree"]!);
            Assert.Equal(new[] { 1, 2 }, reward["userWeeklyPassInfo"]!["normalRewardStep"]!.AsArray().Select(row => (int)row!));
            Assert.Equal(new[] { 1, 2 }, reward["userWeeklyPassInfo"]!["addRewardStep"]!.AsArray().Select(row => (int)row!));
            Assert.DoesNotContain(reward["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == 2106);
        }
        clock.Now = clock.Now.AddDays(1);
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var data = (await Send(http, session, "SyncData"))["desc"]!;
            Assert.Equal(110, (int)data["userWeeklyPassInfo"]!["passPoint"]!);
            Assert.Equal(17, (int)data["userWeeklyPassInfo"]!["testUnknown"]!);
            Assert.Empty((await Send(http, session, missions))["desc"]!["completeAchievementIDList"]!.AsArray());
            Assert.All((await Send(http, session, "GetWeeklyPassInfo"))["desc"]!["achievement"]!.AsArray(),
                row => Assert.Equal(0, (int)row!["state"]!));
            Assert.Equal(10300, (long)(await Send(http, session, step))["desc"]!["ugi"]!["gcashFree"]!);

            var other = await accounts.CreateAsync("Weekly Pass B");
            await accounts.SelectAsync(other);
            var otherSession = await accounts.OpenSelectedGameSessionAsync();
            await PreparePassAccount(accounts, otherSession, server.Services.GetRequiredService<PassContent>());
            Assert.Equal(0, (int)(await Send(http, otherSession, missions))["desc"]!["userWeeklyPassInfo"]!["passPoint"]!);
            Assert.Equal(5000, ShopPoints.Balance(await Read(accounts, otherSession)));
            clock.Now = DateTimeOffset.Parse("2026-12-21T12:00:00Z");
            var expired = (await Send(http, session, "GetWeeklyPassInfo"))["desc"]!;
            Assert.Equal(1797778800L, (long)expired["userWeeklyPassInfo"]!["passEndTime"]!);
            Assert.Empty(expired["achievement"]!.AsArray());
        }
    }

    private static Task<JsonObject?> PreparePassAccount(AccountAdministration accounts, GameSession session, PassContent rules) =>
        accounts.ExecuteAsync(session.Binding, (account, _) =>
        {
            var stages = StoryClearProgress.Project(account);
            StoryClearProgress.RecordClear(account, stages, rules.FutureUnlockStage, 3);
            if (rules.WeeklyUnlockStage != rules.FutureUnlockStage)
                StoryClearProgress.RecordClear(account, stages, rules.WeeklyUnlockStage, 3);
            var info = account.Progress.Single(row => row.Name == "accountInfo");
            var profile = JsonNode.Parse(info.ValueJson)!;
            profile["sLv"] = rules.WeeklyUnlockLevel;
            info.ValueJson = profile.ToJsonString();
            account.Balances.Single(row => row.Resource == "gcashFree").Amount = 10_000;
            account.Balances.Single(row => row.Resource == "gcoin").Amount = 1_000_000;
            ShopPoints.SetBalance(account, 5000);
            return new JsonObject();
        });
}

public sealed partial class WarWebTests
{
    [Fact]
    public async Task FuturePassRecordsTimelineParticipationOnceAndRefreshesFromSavedProgress()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3) { Now = DateTimeOffset.Parse("2026-12-16T12:00:00Z") };
        try
        {
            SetupTimelineOpponentFixture(directory);
            await using var server = new WarServer(directory, _ => 0, clock);
            using var http = server.CreateClient();
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            var session = await Open(admin, "Pass Timeline fixture");
            var content = server.Services.GetRequiredService<PassContent>();
            await admin.ExecuteAsync(session.Binding, (account, _) =>
            {
                StoryClearProgress.RecordClear(account, StoryClearProgress.Project(account), content.FutureUnlockStage, 3);
                return new JsonObject();
            });
            await FriendSend(http, session, "RenewalMatchingArena?isFree=1&currentDeckNo=1&startIndex=0&cKey=pass-match");
            var start = await FriendSend(http, session, "RenewalStartArena?currentDeckNo=1&startIndex=0&cKey=pass-start");
            var command = $"RenewalFinishArena?gameKey={start["gameKey"]}&gameResult=2&cKey=pass-finish";
            var finish = await FriendSend(http, session, command);
            Assert.Equal(30, (int)finish["addFuturePassPoint"]!);
            Assert.Null((await FriendSend(http, session, command))["addFuturePassPoint"]);
            Assert.Null((await FriendSend(http, session, command + "-new"))["addFuturePassPoint"]);
            Assert.Equal(30, (int)(await FriendSend(http, session, "GetFuturePassInfo?"))["futurePassPoint"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
