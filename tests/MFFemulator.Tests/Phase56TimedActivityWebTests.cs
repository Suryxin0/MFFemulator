using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task Phase56DiceTasksCountOnCompletionAndClaimWithinTheRightDayAndAccount()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-19T14:59:59Z"));
        const int goldTask = 57101030, cardTask = 57101040, groupTask = 57101060;
        const string claim = "GetEventAchievementRewardAll?eNo=9663&cKey=phase56-first";
        const string batch = "CardBatchUpgrade?grade=3&cKey=phase56-card";
        GameSession original;
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            original = await accounts.OpenSelectedGameSessionAsync();
            var data = server.Services.GetRequiredService<ComicCardContent>();
            await accounts.ExecuteAsync(original.Binding, (account, _) =>
            {
                SetLegacyList(account, """{"completeList":[57101030,999999991],"progressList":[],"extension":17}""");
                var card = InventoryChanges.Add(account, 300000023, ComicCardService.ItemType, 1, 1).Single();
                var details = JsonNode.Parse(card.DetailsJson)!.AsObject();
                details["enLv"] = 4;
                details["opt"] = data.FixtureOptions(card.ItemId, 4);
                card.DetailsJson = details.ToJsonString();
                InventoryChanges.Add(account, 9263, 130, 999, 5);
                account.Balances.Single(row => row.Resource == "gcoin").Amount = 1_000_000;
                return new JsonObject();
            });
            var login = (await Send(http, original, "Login"))["desc"]!;
            Assert.Contains(login["events"]!.AsArray(), row => (int?)row?["eventNo"] == 9663);
            var completed = login["achievementList"]!["completeList"]!.AsArray();
            Assert.DoesNotContain(completed, id => (int?)id == goldTask);
            Assert.Contains(completed, id => (int?)id == 999999991);
            Assert.Empty((await Send(http, original, claim.Replace("first", "before")))["desc"]!["completeAchievementIDList"]!.AsArray());

            await accounts.ExecuteAsync(original.Binding, (account, _) =>
            {
                // Isolated setup. The gold and card tasks both use real mutations.
                CurrencyChanges.Spend(account, "gcoin", 500_000);
                return new JsonObject();
            });
            var upgraded = (await Send(http, original, batch))["desc"]!;
            Assert.Equal(1, (int)AchievementRow(upgraded, cardTask)["state"]!);
            Assert.Equal(2, (int)AchievementRow(upgraded, groupTask)["acc"]!);
            await Send(http, original, batch);
            var progress = (await Send(http, original, "GetAchievementList"))["desc"]!;
            Assert.Equal(2, (int)AchievementRow(progress, groupTask)["acc"]!);
            Assert.Equal(1, (int)AchievementRow(progress, goldTask)["state"]!);

            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER phase56_event_reward_abort BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'fixture'); END
                    """);
            await Send(http, original, claim, HttpStatusCode.BadRequest);
            Assert.Equal(0, DiceCount(await Read(accounts, original)));
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER phase56_event_reward_abort");

            var receipt = (await Send(http, original, claim))["desc"]!;
            Assert.Equal(new[] { goldTask, cardTask }, receipt["completeAchievementIDList"]!.AsArray().Select(id => (int)id!));
            Assert.Equal(2, receipt["attachedItemList"]!.AsArray().Count);
            Assert.Equal(2, DiceCount(await Read(accounts, original)));
            Assert.True(JsonNode.DeepEquals(receipt, (await Send(http, original, claim))["desc"]));
            Assert.Equal(2, (int)AchievementRow((await Send(http, original, batch))["desc"]!, cardTask)["state"]!);
            Assert.Empty((await Send(http, original, claim.Replace("first", "new")))["desc"]!["completeAchievementIDList"]!.AsArray());
        }

        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal(2, DiceCount(await Read(accounts, session)));
            Assert.Equal(2, (int)AchievementRow((await Send(http, session, "GetAchievementList"))["desc"]!, goldTask)["state"]!);
            clock.Now = clock.Now.AddSeconds(1);
            Assert.Empty((await Send(http, original, claim))["desc"]!["completeAchievementIDList"]!.AsArray());
            var progress = (await Send(http, session, "GetAchievementList"))["desc"]!;
            Assert.DoesNotContain(progress["achievement"]!.AsArray(), row => (int?)row?["achID"] == goldTask);
            Assert.Equal(2, (int)AchievementRow(progress, groupTask)["acc"]!);
            Assert.DoesNotContain((await Send(http, session, batch))["desc"]!["achievement"]!.AsArray(),
                row => (int?)row?["achID"] == cardTask);
            Assert.Equal(17, (int)Saved(await Read(accounts, session), "achievementList")["extension"]!);
            var other = await accounts.CreateAsync("Phase 56 isolated");
            await accounts.SelectAsync(other);
            var otherSession = await accounts.OpenSelectedGameSessionAsync();
            Assert.Empty((await Send(http, otherSession, claim))["desc"]!["completeAchievementIDList"]!.AsArray());
            await accounts.ResetAsync(other);
            await Send(http, otherSession, claim, HttpStatusCode.Unauthorized);
            Assert.Equal(0, DiceCount(await Read(accounts, await accounts.OpenSelectedGameSessionAsync())));
            clock.Now = DateTimeOffset.FromUnixTimeSeconds(1797865200);
            Assert.DoesNotContain((await Send(http, session, "RenewData"))["desc"]!["events"]!.AsArray(),
                row => (int?)row?["eventNo"] == 9663);
            Assert.Empty((await Send(http, session, claim))["desc"]!["attachedItemList"]!.AsArray());
        }
    }

    [Fact]
    public async Task Phase56EventQuestEarnsTokensForExchangeAndClosesTaskClaimsFirst()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.FromUnixTimeSeconds(1797346799));
        const int goldTask = 2922040;
        const string claim = "GetAchievementReward?achievementID=2922040&cKey=event-quest-gold";
        const string batch = "GetEventAchievementRewardAll?eNo=9644&cKey=event-quest-batch";
        await using var server = fixture.Start(clock);
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        Assert.Contains((await Send(http, session, "Login"))["desc"]!["events"]!.AsArray(),
            row => (int?)row?["eventNo"] == 9644);
        await accounts.ExecuteAsync(session.Binding, (account, _) =>
        {
            // Isolated gold balance and debit exercise the common spend event.
            account.Balances.Single(row => row.Resource == "gcoin").Amount = 50_000_000;
            CurrencyChanges.Spend(account, "gcoin", 50_000_000);
            return new JsonObject();
        });
        var ready = (await Send(http, session, "GetAchievementList"))["desc"]!;
        Assert.Equal(1, (int)AchievementRow(ready, goldTask)["state"]!);
        var reward = (await Send(http, session, claim))["desc"]!;
        Assert.Equal(goldTask, (int)reward["completeAchievementID"]!);
        Assert.Equal(70, (int)Assert.Single(reward["attachedItemList"]!.AsArray())!["qty"]!);
        Assert.Empty((await Send(http, session, batch))["desc"]!["completeAchievementIDList"]!.AsArray());
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Null((await Send(http, session, claim))["desc"]!["completeAchievementID"]);
        Assert.DoesNotContain((await Send(http, session, "Login"))["desc"]!["events"]!.AsArray(),
            row => (int?)row?["eventNo"] == 9644);
        var bought = (await Send(http, session, "BuyGoods?goodsID=60122673&cKey=earned-token-exchange"))["desc"]!;
        Assert.Equal(1_000_000, (int)bought["ugi"]!["gcoin"]!);
    }

    private static long DiceCount(Account account) => account.Items.Where(item => item.ItemId == 440).Sum(item => item.Quantity);
}
