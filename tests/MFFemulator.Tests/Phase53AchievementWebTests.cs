using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task Phase53CategoryClaimPreservesLegacyProgressAndPostsLevelRewardOnce()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T01:00:01Z"));
        var claim = $"GetAchievementCategoryRewardAll?categoryID=3&achievementIDList={Encode("40010,40020")}&cKey=category";
        const string level = "GetAchievementLevelReward?cKey=level";
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                var profile = account.Progress.Single(row => row.Name == "accountInfo");
                var details = JsonNode.Parse(profile.ValueJson)!;
                details["achievementPoint"] = 90;
                profile.ValueJson = details.ToJsonString();
                SetLegacyList(account, """
                    {"completeList":[40010,900000000],"extension":{"known":5},
                     "progressList":[{"achID":900000001,"acc":7,"state":1,"legacyExtension":17}]}
                    """);
                return new JsonObject();
            });

            var projected = (await Send(http, session, "GetAchievementList"))["desc"]!;
            Assert.Equal(2, (int)AchievementRow(projected, 40010)["state"]!);
            Assert.Equal(1, (int)AchievementRow(projected, 40020)["state"]!);
            Assert.Equal(17, (int)AchievementRow(projected, 900000001)["legacyExtension"]!);

            var receipt = (await Send(http, session, claim))["desc"]!;
            Assert.Equal("40020", (string)receipt["completeAchievementIDlist"]!);
            Assert.Equal(100, (int)receipt["achievementPoint"]!);
            Assert.Equal(2, (int)receipt["achievementLv"]!);
            Assert.Equal(40, (int)Assert.Single(receipt["attachedItemList"]!.AsArray())!["qty"]!);
            Assert.True(JsonNode.DeepEquals(receipt, (await Send(http, session, claim))["desc"]));
            var afterCategory = Saved(await Read(accounts, session), "achievementList");
            Assert.Equal(5, (int)afterCategory["extension"]!["known"]!);
            Assert.Contains(afterCategory["completeList"]!.AsArray(), id => (int?)id == 900000000);

            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER phase53_level_reward_abort BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'fixture'); END
                    """);
            await Send(http, session, level, HttpStatusCode.BadRequest);
            Assert.Equal(1, (int)Saved(await Read(accounts, session), "accountInfo")["achievementRewardedLv"]!);
            Assert.DoesNotContain((await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray(),
                row => (int?)row?["sType"] == 11);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER phase53_level_reward_abort");
            var rewarded = (await Send(http, session, level))["desc"]!;
            Assert.Equal(2, (int)rewarded["achievementRewardedLv"]!);
            Assert.Equal(1, (int)rewarded["isSendMail"]!);
        }

        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal(2, (int)(await Send(http, session, level))["desc"]!["achievementRewardedLv"]!);
            var mail = Assert.Single((await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray(),
                row => (int?)row?["sType"] == 11)!;
            Assert.Equal(1683, (int)mail["aID"]!);
            var acquire = $"AcquireMailItem?mailNo={mail["no"]}&chosenType=0&pickItemID=-1&cKey=acquire-level";
            Assert.NotEmpty((await Send(http, session, acquire))["desc"]!["attachList"]!.AsArray());
            Assert.Empty((await Send(http, session, "GetAchievementLevelReward?cKey=level-new"))["desc"]!["attachedItemList"]!.AsArray());
            var otherId = await accounts.CreateAsync("Isolated achievement account");
            await accounts.SelectAsync(otherId);
            var other = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal(1, (int)(await Send(http, other, level))["desc"]!["achievementRewardedLv"]!);
            Assert.DoesNotContain((await Send(http, other, "GetMailList"))["desc"]!["mailList"]!.AsArray(),
                row => (int?)row?["sType"] == 11);
        }
    }

    [Fact]
    public async Task Phase53WeeklyProgressUsesNewDailyCompletionsAndResetsAtTheWeekBoundary()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T01:00:01Z"));
        const int weekly = 20110;
        const string claim = "GetAchievementDailyRewardAll?cKey=batch-weekly";
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var login = (await Send(http, session, "Login"))["desc"]!;
            var reset = DateTimeOffset.Parse("2026-12-25T01:00:00Z");
            Assert.Equal(reset.ToUnixTimeSeconds(), (long)login["nextWeeklyResetTime"]!);
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                SetLegacyList(account, """
                    {"progressList":[{"achID":1011100,"acc":10000,"state":2},{"achID":20110,"acc":6,"state":2}],
                     "completeList":[1011100,20110]}
                    """);
                account.Balances.Single(row => row.Resource == "gcoin").Amount = 100_000;
                return new JsonObject();
            });
            Assert.Equal(0, (int)AchievementRow((await Send(http, session, "GetAchievementList"))["desc"]!, weekly)["acc"]!);
            for (var i = 0; i < 6; i++)
            {
                var refresh = $"ChangeFarmingRewardHero?cKey=weekly-dimension-{i}";
                var result = await Send(http, session, refresh);
                Assert.True(JsonNode.DeepEquals(result, await Send(http, session, refresh)));
                var current = (await Send(http, session, "GetAchievementList"))["desc"]!;
                Assert.Equal(i + 1, (int)AchievementRow(current, weekly)["acc"]!);
                if (i < 5) clock.Now = clock.Now.AddDays(1);
            }
            var paid = (await Send(http, session, claim))["desc"]!;
            Assert.Contains(weekly.ToString(), ((string)paid["completeAchievementIDlist"]!).Split(','));
            Assert.Contains(paid["attachedItemList"]!.AsArray(), reward => (int?)reward?["type"] == 2 && (int?)reward?["qty"] == 55);
            Assert.True(JsonNode.DeepEquals(paid, (await Send(http, session, claim))["desc"]));
        }

        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var current = (await Send(http, session, "GetAchievementList"))["desc"]!;
            Assert.Equal(2, (int)AchievementRow(current, weekly)["state"]!);
            Assert.Empty((await Send(http, session, "GetAchievementDailyRewardAll?cKey=batch-new"))["desc"]!["attachedItemList"]!.AsArray());
            clock.Now = DateTimeOffset.Parse("2026-12-25T01:00:00Z");
            var renew = (await Send(http, session, "RenewData"))["desc"]!;
            Assert.Equal(clock.Now.AddDays(7).ToUnixTimeSeconds(), (long)renew["nextWeeklyResetTime"]!);
            var late = (await Send(http, session, claim))["desc"]!;
            Assert.Empty((string)late["completeAchievementIDlist"]!);
            Assert.Empty(late["attachedItemList"]!.AsArray());
            Assert.Equal(0, (int)AchievementRow(late, weekly)["state"]!);
            var historical = Saved(await Read(accounts, session), "achievementList");
            Assert.Contains(historical["completeList"]!.AsArray(), id => (int?)id == weekly);
        }
    }

    private static JsonNode AchievementRow(JsonNode result, int id) =>
        Assert.Single(result["achievement"]!.AsArray(), row => (int?)row?["achID"] == id)!;

    private static void SetLegacyList(Account account, string json)
    {
        var saved = account.Progress.SingleOrDefault(row => row.Name == "achievementList");
        if (saved is null)
            account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "achievementList", ValueJson = json });
        else
            saved.ValueJson = json;
    }
}
