using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task MonthlyAttendancePostsOnceAtTheObservedResetAndRecoversAfterRollback()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T14:59:58Z"));
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal(0, (int)(await Send(http, session, "Login"))["desc"]!["attendanceCount"]!);
            var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER monthly_attendance_test_failure BEFORE INSERT ON Progress
                    WHEN NEW.Name = 'monthlyAttendance' BEGIN SELECT RAISE(ABORT, 'fixture'); END
                    """);
            await Send(http, session, "AttendanceInfo", HttpStatusCode.BadRequest);
            Assert.DoesNotContain((await Read(accounts, session)).Progress,
                row => row.Name is "monthlyAttendance" or "mailboxMessages");
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER monthly_attendance_test_failure");
            var first = await Send(http, session, "AttendanceInfo?cKey=monthly-one");
            Assert.Equal(100, (int)first["desc"]!["attendanceRewardGroupID"]!);
            Assert.Equal(1, (int)first["desc"]!["attendanceCount"]!);
            var repeated = await Send(http, session, "AttendanceInfo?cKey=monthly-again");
            Assert.Equal(1, (int)repeated["desc"]!["unreadMailCount"]!);
            var mail = Assert.Single((await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray())!;
            Assert.Equal(10, (int)mail["sType"]!);
            Assert.Equal(1049, (int)mail["aID"]!);
            Assert.Equal(7 * 86400, (long)mail["kt"]! - (long)mail["st"]!);
        }
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal(1, (int)(await Send(http, session, "Login"))["desc"]!["attendanceCount"]!);
            clock.Now = clock.Now.AddSeconds(2);
            var second = await Send(http, session, "AttendanceInfo?cKey=monthly-two");
            Assert.Equal(2, (int)second["desc"]!["attendanceCount"]!);
            var mails = (await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray();
            Assert.Equal(new[] { 1049, 2154 }, mails.Select(row => (int)row!["aID"]!));
            var select = server.Services.GetRequiredService<MailboxContent>().Selectors[2154][0];
            var awarded = (await Send(http, session,
                $"AcquireMailItem?mailNo={mails[1]!["no"]}&chosenType=1&pickItemID={select.Value}&cKey=month-selector"))["desc"]!;
            Assert.Equal(select.Quantity, (int)Assert.Single(awarded["attachList"]!.AsArray())!["qty"]!);
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                var progress = account.Progress.Single(row => row.Name == "monthlyAttendance");
                var saved = JsonNode.Parse(progress.ValueJson)!;
                saved["extension"] = 7;
                progress.ValueJson = saved.ToJsonString();
                return new JsonObject();
            });
            var calendar = server.Services.GetRequiredService<SessionActivityContent>().Attendance[100];
            for (var day = 3; day <= calendar.Count; day++)
            {
                clock.Now = clock.Now.AddDays(1);
                var earned = (await Send(http, session, "AttendanceInfo"))["desc"]!;
                Assert.Equal(day, (int)earned["attendanceCount"]!);
                var delivered = Assert.Single((await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray(),
                    row => (int?)row?["sType"] == 10 && (long?)row?["st"] == clock.Now.ToUnixTimeSeconds())!;
                Assert.Equal(calendar[day].Type, (int)delivered["aType"]!);
                Assert.Equal(calendar[day].Value, (int)delivered["aID"]!);
                Assert.Equal(calendar[day].Quantity, (int)delivered["aQty"]!);
                if (day != 7) continue;
                var opened = (await Send(http, session,
                    $"AcquireMailItem?mailNo={delivered["no"]}&chosenType=2&cKey=month-open-1091"))["desc"]!;
                Assert.Equal(204010701, (int)opened["sendMailItem"]!["value"]!);
                var iso = Assert.Single((await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray(),
                    row => (int?)row?["sType"] == 35 && (int?)row?["aID"] == 204010701)!;
                var receive = $"AcquireMailItem?mailNo={iso["no"]}&chosenType=2&cKey=month-claim-1091";
                await Send(http, session, receive);
                await Send(http, session, receive);
                Assert.Single((await Read(accounts, session)).Items, item => item.ItemId == 204010701);
            }
            clock.Now = clock.Now.AddDays(1);
            Assert.Equal(1, (int)(await Send(http, session, "AttendanceInfo"))["desc"]!["attendanceCount"]!);
            Assert.Equal(7, (int)Saved(await Read(accounts, session), "monthlyAttendance")["extension"]!);
            var other = await accounts.CreateAsync("Attendance B");
            await accounts.SelectAsync(other);
            var otherSession = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal(1, (int)(await Send(http, otherSession, "AttendanceInfo"))["desc"]!["attendanceCount"]!);
        }
    }

    [Fact]
    public async Task ManualAttendanceUsesOnlyTheSavedGroupAndKeepsItsClaimAcrossRestart()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T15:00:00Z"));
        const string claim = "GetAttendanceDirectReward?aID=8&rCnt=1&cKey=attendance-manual";
        long goldAfter;
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal(0, (int)(await Send(http, session, "GetAttendanceDirectInfo"))["desc"]!["directAttendanceID"]!);
            Assert.Null((await Send(http, session, "SyncData"))["desc"]!["daInfo"]);
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "daInfo",
                    ValueJson = """{"directAttendanceID":8,"directAttendanceCount":2,"directAttendanceReward":"","directAttendanceRewardTime":0,"unknown":"preserved"}""" });
                return new JsonObject();
            });
            var before = (await Read(accounts, session)).Balances.Single(row => row.Resource == "gcoin").Amount;
            var rewarded = (await Send(http, session, claim))["desc"]!;
            goldAfter = (long)rewarded["ugi"]!["gcoin"]!;
            Assert.Equal(before + 500_000, goldAfter);
            Assert.Equal("1", (string)rewarded["directAttendanceReward"]!);
            Assert.Equal(0, (int)rewarded["isSendMail"]!);
        }
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal(goldAfter, (long)(await Send(http, session, claim))["desc"]!["ugi"]!["gcoin"]!);
            var repeated = (await Send(http, session, claim + "-distinct"))["desc"]!;
            Assert.Empty(repeated["attachedItemList"]!.AsArray());
            var saved = (await Send(http, session, "RenewData"))["desc"]!["daInfo"]!;
            Assert.Equal("preserved", (string)saved["unknown"]!);
            Assert.Equal("1", (string)saved["directAttendanceReward"]!);
            var next = (await Send(http, session, "GetAttendanceDirectReward?aID=8&rCnt=2&cKey=next"))["desc"]!;
            var ticket = Assert.Single(next["updateItemList"]!.AsArray())!;
            Assert.Equal(2704, (int)ticket["id"]!);
            Assert.Equal("1,2", (string)next["directAttendanceReward"]!);
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                var progress = account.Progress.Single(row => row.Name == "daInfo");
                var state = JsonNode.Parse(progress.ValueJson)!;
                state["directAttendanceCount"] = 72;
                progress.ValueJson = state.ToJsonString();
                return new JsonObject();
            });
            var mailed = (await Send(http, session, "GetAttendanceDirectReward?aID=8&rCnt=72&cKey=selector"))["desc"]!;
            Assert.Equal(2, (int)mailed["isSendMail"]!);
            var mail = Assert.Single((await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray())!;
            Assert.Equal(2363, (int)mail["aID"]!);
        }
    }

    [Fact]
    public async Task DailyQuizKeepsItsDrawAndGrantsExperienceAndAnswersExactlyOnce()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-16T14:59:58Z"));
        string wire;
        long answeredEnergy;
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var rules = server.Services.GetRequiredService<SessionActivityContent>();
            var pass = server.Services.GetRequiredService<PassContent>();
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                // Isolated entry state for the quiz and current pass season.
                StoryClearProgress.RecordClear(account, StoryClearProgress.Project(account), rules.QuizUnlockStage, 3);
                StoryClearProgress.RecordClear(account, StoryClearProgress.Project(account), pass.FutureUnlockStage, 3);
                var row = account.Progress.Single(entry => entry.Name == "accountInfo");
                var profile = JsonNode.Parse(row.ValueJson)!;
                profile["sLv"] = 44;
                profile["sExp"] = 0;
                row.ValueJson = profile.ToJsonString();
                return new JsonObject();
            });
            var start = (await Send(http, session, "StartQuiz?cKey=quiz-start"))["desc"]!;
            var rows = start["mql"]!.AsArray();
            Assert.Equal(5, rows.Count);
            Assert.Equal(5, rows.Select(row => (int)row!["mqid"]!).Distinct().Count());
            Assert.Equal(Enumerable.Range(1, 5), rows.Select(row => (int)row!["mqi"]!));
            var question = (int)rows[0]!["mqid"]!;
            var rule = rules.Quiz[question];
            Assert.Equal(Enumerable.Range(1, rule.Options),
                rows[0]!["mqaol"]!.AsArray().Select(option => (int)option!).Order());
            Assert.True(JsonNode.DeepEquals(rows, (await Send(http, session, "StartQuiz?cKey=quiz-again"))["desc"]!["mql"]));
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                var progress = account.Progress.Single(row => row.Name == "dailyQuiz");
                var saved = JsonNode.Parse(progress.ValueJson)!;
                saved["questions"]![0]!["extension"] = 7;
                progress.ValueJson = saved.ToJsonString();
                return new JsonObject();
            });
            wire = $"GetQuizReward?quizID={question}&answer={rule.Answer}&cKey=sent-correct";
            var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER daily_quiz_test_failure BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'fixture'); END
                    """);
            await Send(http, session, wire, HttpStatusCode.BadRequest);
            Assert.True(JsonNode.DeepEquals(rows, (await Send(http, session, "Login"))["desc"]!["mql"]));
            Assert.Equal(0, (int)(await Send(http, session, "GetFuturePassInfo"))["desc"]!["futurePassPoint"]!);
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER daily_quiz_test_failure");
            var correct = (await Send(http, session, wire))["desc"]!;
            Assert.Equal(2, (int)correct["mql"]![0]!["mqst"]!);
            Assert.Equal(rule.ShieldExperience, (int)correct["shieldExp"]!);
            Assert.Equal(rule.Correct.Quantity, (int)Assert.Single(correct["attachedItemList"]!.AsArray())!["qty"]!);
            Assert.Equal((long)start["ugi"]!["ge"]! + rule.Correct.Quantity, (long)correct["energy"]!);
            Assert.Equal(7, (int)Saved(await Read(accounts, session), "dailyQuiz")["questions"]![0]!["extension"]!);
            var wrongQuestion = (int)rows[1]!["mqid"]!;
            var wrongRule = rules.Quiz[wrongQuestion];
            var wrongAnswer = Enumerable.Range(1, wrongRule.Options).First(option => option != wrongRule.Answer);
            var wrong = (await Send(http, session, $"GetQuizReward?quizID={wrongQuestion}&answer={wrongAnswer}&cKey=sent-wrong"))["desc"]!;
            Assert.Equal(1, (int)wrong["mql"]![1]!["mqst"]!);
            Assert.Equal(rule.ShieldExperience + wrongRule.ShieldExperience, (int)wrong["shieldExp"]!);
            answeredEnergy = (long)wrong["energy"]!;
            Assert.Equal((long)correct["energy"]! + wrongRule.Incorrect.Quantity, answeredEnergy);
            Assert.Equal(10, (int)(await Send(http, session, "GetFuturePassInfo"))["desc"]!["futurePassPoint"]!);
        }
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var reopened = (await Send(http, session, wire))["desc"]!;
            Assert.Equal(answeredEnergy, (long)reopened["energy"]!);
            Assert.Equal(1, (int)reopened["mql"]![1]!["mqst"]!);
            Assert.Empty((await Send(http, session, wire + "-distinct"))["desc"]!["attachedItemList"]!.AsArray());
            Assert.Equal(10, (int)(await Send(http, session, "GetFuturePassInfo"))["desc"]!["futurePassPoint"]!);
            clock.Now = clock.Now.AddSeconds(2);
            var late = (await Send(http, session, wire))["desc"]!;
            Assert.Empty(late["mql"]!.AsArray());
            Assert.Empty(late["attachedItemList"]!.AsArray());
            Assert.All((await Send(http, session, "StartQuiz"))["desc"]!["mql"]!.AsArray(),
                row => Assert.Equal(0, (int)row!["mqst"]!));
            var other = await accounts.CreateAsync("Unplayed quiz");
            await accounts.SelectAsync(other);
            var otherSession = await accounts.OpenSelectedGameSessionAsync();
            Assert.Empty((await Send(http, otherSession, "GetAchievementList"))["desc"]!["mql"]!.AsArray());
        }
    }
}
