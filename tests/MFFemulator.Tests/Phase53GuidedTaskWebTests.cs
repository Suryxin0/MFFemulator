using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Persistence;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task GuidedTaskSelectionClaimsAndTipRewardsSurviveRetriesAndRestart()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T14:00:00Z"));
        var quest = 0;
        long other;
        long balance;
        const int first = 31100010;
        const int next = 31100020;
        const string claim = "GetGrowthMissionAchievementReward?achievementID=31100010&cKey=guide-claim";
        const string tip = "GetGuideTipReward?pageID=10301&cKey=guide-tip";
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            other = await accounts.CreateAsync("Other guided task player");
            var rules = server.Services.GetRequiredService<GuidedTaskContent>();
            var existing = (await Read(accounts, session)).Characters
                .Select(row => (int?)JsonNode.Parse(row.DetailsJson)?["gid"]).ToHashSet();
            var choice = rules.Missions.First(row => row.Group == 20100 && !existing.Contains(row.HeroGroup));
            quest = choice.Id;
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                // Isolated starting point and stale same-chain row from an earlier guide.
                StoryClearProgress.RecordClear(account, StoryClearProgress.Project(account), rules.UnlockStage, 3);
                var row = GuideFragment(account, "achievementList");
                var history = JsonNode.Parse(row.ValueJson)!.AsObject();
                if (history["progressList"] is not JsonArray rows) history["progressList"] = rows = [];
                rows.Add(new JsonObject
                    { ["achID"] = first, ["acc"] = 10, ["state"] = 1, ["opaque"] = 51 });
                row.ValueJson = history.ToJsonString();
                return new JsonObject();
            });
            var selected = (await Send(http, session, $"SelectGrowthMission?missionID={quest}&cKey=guide-start"))["desc"]!;
            Assert.Equal(choice.HeroGroup, (int)selected["newHeroInfo"]!["gid"]!);
            Assert.Equal(first, (int)selected["growthMissionInfo"]!["achievementID"]!);
            Assert.Equal(0, (int)selected["achievement"]![0]!["acc"]!);
            var selectedAgain = (await Send(http, session, $"SelectGrowthMission?missionID={quest}&cKey=guide-start"))["desc"]!;
            Assert.Equal(choice.Hero, (int)selectedAgain["newHeroInfo"]!["id"]!);
            Assert.Empty((await Send(http, session, claim + "-premature"))["desc"]!["attachedItemList"]!.AsArray());
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                DailyAchievementEvents.Record(account, DailyAchievementActivity.DimensionCleared, 10);
                return new JsonObject();
            });
            var current = (await Send(http, session, "GetAchievementList"))["desc"]!["achievement"]!.AsArray();
            var ready = Assert.Single(current, row => (int?)row?["achID"] == first)!;
            Assert.Equal(10, (int)ready["acc"]!);
            Assert.Equal(1, (int)ready["state"]!);
            Assert.Equal(51, (int)ready["opaque"]!);
            balance = (await Read(accounts, session)).Balances.Single(row => row.Resource == "gcoin").Amount;

            var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER guided_task_test_failure BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'fixture'); END
                    """);
            await Send(http, session, claim, HttpStatusCode.BadRequest);
            var afterFailure = await Read(accounts, session);
            Assert.Equal(first, (int)Saved(afterFailure, "growthMissionInfo")["achievementID"]!);
            Assert.Equal(balance, afterFailure.Balances.Single(row => row.Resource == "gcoin").Amount);
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER guided_task_test_failure");
            var rewarded = (await Send(http, session, claim))["desc"]!;
            Assert.Equal(next, (int)rewarded["growthMissionInfo"]!["achievementID"]!);
            Assert.Equal(first, (int)rewarded["completeAchievementID"]!);
            Assert.Contains(rewarded["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == choice.MasteryMaterial);
            Assert.Contains((await Read(accounts, session)).Items, row => row.ItemId == choice.MasteryMaterial && row.Quantity >= 15);
            Assert.Equal(balance + 600_000, (long)rewarded["coin"]!);
            var tipped = (await Send(http, session, tip))["desc"]!;
            Assert.Contains(tipped["guideTipRewardList"]!.AsArray(), row => (int?)row == 10301);
            balance += 700_000;
            Assert.Equal(balance, (long)tipped["ugi"]!["gcoin"]!);
        }

        await using var restarted = fixture.Start(clock);
        using var client = restarted.CreateClient();
        var reopened = Admin(restarted);
        var owner = await reopened.OpenSelectedGameSessionAsync();
        var replay = (await Send(client, owner, claim))["desc"]!;
        Assert.Equal(quest, (int)replay["growthMissionInfo"]!["missionID"]!);
        Assert.Equal(next, (int)replay["growthMissionInfo"]!["achievementID"]!);
        Assert.Equal(balance, (long)replay["coin"]!);
        Assert.Empty((await Send(client, owner, claim + "-new"))["desc"]!["attachedItemList"]!.AsArray());
        Assert.Equal(balance, (long)(await Send(client, owner, tip))["desc"]!["ugi"]!["gcoin"]!);
        Assert.Empty((await Send(client, owner, tip + "-new"))["desc"]!["attachedItemList"]!.AsArray());
        await reopened.SelectAsync(other);
        var unrelated = await reopened.OpenSelectedGameSessionAsync();
        Assert.Equal(0, (int)(await Send(client, unrelated, "Login"))["desc"]!["growthMissionInfo"]!["missionID"]!);
        Assert.DoesNotContain((await Send(client, unrelated, "Login2"))["desc"]!["guideTipRewardList"]!.AsArray(),
            row => (int?)row == 10301);
    }

    [Fact]
    public async Task GuidedTaskSkillPreviewCompletesOnlyTheActiveStepAndKeepsImportedViews()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        await accounts.ExecuteAsync(session.Binding, (account, _) =>
        {
            var growth = GuideFragment(account, "growthMissionInfo");
            var state = JsonNode.Parse(growth.ValueJson)!;
            state["missionID"] = 20101;
            state["heroGroupID"] = 14;
            state["achievementID"] = 31100200;
            state["opaque"] = true;
            growth.ValueJson = state.ToJsonString();
            GuideFragment(account, "sagInfo").ValueJson = """{"accScore":9,"nextRewardMissioID":202,"unknown":42}""";
            GuideFragment(account, "userNextDayMissionInfo").ValueJson = """{"missionIDInfo":[],"resetTime":1797354141,"unknown":43}""";
            return new JsonObject();
        });
        const string preview = "CheckSpecificAchievement?achievementType=252&value1=0&value2=0&count=1&cKey=skill-preview";
        var result = (await Send(http, session, preview))["desc"]!["achievement"]!.AsArray();
        Assert.Equal(31100200, (int)Assert.Single(result)!["achID"]!);
        Assert.Equal(1, (int)result[0]!["acc"]!);
        var rewarded = (await Send(http, session, "GetGrowthMissionAchievementReward?achievementID=31100200&cKey=preview-claim"))["desc"]!;
        Assert.Equal(31100210, (int)rewarded["growthMissionInfo"]!["achievementID"]!);
        Assert.True((bool)rewarded["growthMissionInfo"]!["opaque"]!);
        var late = (await Send(http, session, preview))["desc"]!["achievement"]!.AsArray();
        Assert.Equal(31100210, (int)Assert.Single(late)!["achID"]!);
        Assert.Equal(42, (int)(await Send(http, session, "Login"))["desc"]!["sagInfo"]!["unknown"]!);
        Assert.Equal(43, (int)(await Send(http, session, "Login2"))["desc"]!["userNextDayMissionInfo"]!["unknown"]!);
    }

    private static AccountProgress GuideFragment(Account account, string name)
    {
        if (account.Progress.SingleOrDefault(entry => entry.Name == name) is { } fragment) return fragment;
        fragment = new AccountProgress { Name = name, ValueJson = "{}" };
        account.Progress.Add(fragment);
        return fragment;
    }

    [Fact]
    public async Task GuidedTaskAcademyClaimsBankedStagesAndReplaysAgainstCurrentState()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        await accounts.ExecuteAsync(session.Binding, (account, _) =>
        {
            GuideFragment(account, "sagInfo").ValueJson = """
                {"accScore":11,"nextRewardMissioID":117,"gaList":[],"slotResetCnt":0,"dailyCnt":0,"unknown":42}
                """;
            return new JsonObject();
        });
        var balance = (await Read(accounts, session)).Balances.Single(row => row.Resource == "gcashFree").Amount;
        const string claim = "GetShieldAcademyGuideMissionReward?cKey=academy-claim";
        var result = (await Send(http, session, claim))["desc"]!;
        Assert.Equal(120, (int)result["sagInfo"]!["nextRewardMissioID"]!);
        Assert.Equal(0, (int)result["sagInfo"]!["accScore"]!);
        Assert.Equal(42, (int)result["sagInfo"]!["unknown"]!);
        Assert.Equal(1008206, (int)Assert.Single(result["newHeroList"]!.AsArray())!["id"]!);
        Assert.Equal(balance + 15, (long)result["ugi"]!["gcashFree"]!);
        Assert.Equal(3, result["attachedItemList"]!.AsArray().Count);
        Assert.Equal(balance + 15, (long)(await Send(http, session, claim))["desc"]!["ugi"]!["gcashFree"]!);
        Assert.Empty((await Send(http, session, claim + "-new"))["desc"]!["attachedItemList"]!.AsArray());
        Assert.Contains((await Read(accounts, session)).Characters, row => row.CharacterId == 1008206);
    }
}
