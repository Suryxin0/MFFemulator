using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Warzone;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task WarzoneActualBattlePlacementDailyRewardsHistoryAndPass()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(new(2026, 12, 18, 5, 0, 0, TimeSpan.Zero));
        await using var server = fixture.Start(clock);
        using var client = server.CreateClient();
        var admin = Admin(server);
        var firstId = await admin.CreateAsync("Otherworld attacker");
        var secondId = await admin.CreateAsync("Otherworld first defender");
        var thirdId = await admin.CreateAsync("Otherworld second defender");

        async Task<(GameSession Session, int Hero, string Deck)> Setup(long id)
        {
            await admin.SelectAsync(id);
            var session = await admin.OpenSelectedGameSessionAsync();
            var account = await Read(admin, session);
            var hero = (int)JsonNode.Parse(account.Characters.First().DetailsJson)!["gid"]!;
            var deck = Encode($"{hero}-0-0-0");
            await Send(client, session, $"SaveWarZoneDeck?deckInfo={deck}&teamBuffPreset=1&cKey=save");
            return (session, hero, deck);
        }

        var attacker = await Setup(firstId);
        var defender = await Setup(secondId);
        var alternate = await Setup(thirdId);
        const int playTaskId = 1018190;
        await admin.ExecuteAsync(attacker.Session.Binding, (account, _) =>
        {
            account.Balances.Single(row => row.Resource == "gcoin").Amount = 2_000;
            UseDailyAchievementRoster(account, playTaskId);
            return account;
        });
        async Task<int> PlaysForAchievement()
        {
            var response = await Send(client, attacker.Session, "GetAchievementList");
            return (int)response["desc"]!["achievement"]!.AsArray().Single(row => (int?)row?["achID"] == playTaskId)!["acc"]!;
        }

        var before = await Read(admin, attacker.Session);
        var gold = before.Balances.Single(row => row.Resource == "gcoin").Amount;
        var tickets = before.Items.Single(row => row.ItemType == 301);
        var first = (await Send(client, attacker.Session, "MatchingWarZone?isRematch=0&cKey=match-first"))["desc"]!;
        Assert.Equal(secondId, (long)first["opponent"]!["uID"]!);
        var reroll = (await Send(client, attacker.Session, "MatchingWarZone?isRematch=1&cKey=match-free"))["desc"]!;
        Assert.Equal(thirdId, (long)reroll["opponent"]!["uID"]!);
        Assert.Equal(gold, (long)reroll["ugi"]!["gcoin"]!);
        Assert.Equal(0, (int)reroll["wzInfo"]!["rCount"]!);
        var pay = (await Send(client, attacker.Session, "MatchingWarZone?isRematch=1&cKey=match-paid"))["desc"]!;
        Assert.Equal(secondId, (long)pay["opponent"]!["uID"]!);
        Assert.Equal(gold - 500, (long)pay["ugi"]!["gcoin"]!);
        Assert.Equal(1, (int)pay["wzInfo"]!["rCount"]!);
        Assert.True(JsonNode.DeepEquals(pay, (await Send(client, attacker.Session, "MatchingWarZone?isRematch=1&cKey=match-paid"))["desc"]!));
        Assert.Empty((await Send(client, attacker.Session, "GetWarZoneRankingList?seasonID=24&page=1"))["desc"]!["wzRanking"]!.AsArray());
        Assert.Equal(0, await PlaysForAchievement());

        string? firstAutoFinish = null;
        string? lastFinish = null;
        for (var index = 0; index < 6; index++)
        {
            if (index > 0)
                await Send(client, attacker.Session, $"MatchingWarZone?isRematch=0&cKey=match-{index}");
            var autoRun = index < 3 ? index + 1 : 0;
            var request = $"StartWarZone?deckInfo={attacker.Deck}&teamBuffPreset=1&isRematch=0&autoRunCount={autoRun}" +
                $"&autoRunClearTicketISN={tickets.InstanceId}&cKey=play-{index}";
            if (index == 1)
            {
                var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var db = await dbFactory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("""
                        CREATE TRIGGER phase55_warzone_start_failure BEFORE INSERT ON StoryRuns
                        WHEN NEW.StageId = 630101 BEGIN SELECT RAISE(ABORT, 'fixture'); END
                        """);
                await Send(client, attacker.Session, request, HttpStatusCode.BadRequest);
                Assert.Equal(tickets.Quantity, (await Read(admin, attacker.Session)).Items.Single(row => row.ItemType == 301).Quantity);
                await using (var db = await dbFactory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER phase55_warzone_start_failure");
            }
            var started = (await Send(client, attacker.Session, request))["desc"]!;
            Assert.True(JsonNode.DeepEquals(started, (await Send(client, attacker.Session, request))["desc"]));
            Assert.Equal(firstId, (long)started["playerData"]!["uID"]!);
            Assert.Equal(secondId, (long)started["opponentData"]!["uID"]!);
            var mine = Encode($"{attacker.Hero}-100-100");
            var opponent = Encode($"{defender.Hero}-100-{(index < 5 ? 0 : 100)}");
            var finishRequest = $"FinishWarZone?gameKey={(long)started["gameKey"]!}&myHeroInfo={mine}&opponentHeroInfo={opponent}&clearTime=300";
            if (index == 0) firstAutoFinish = finishRequest;
            lastFinish = finishRequest;
            var result = (await Send(client, attacker.Session, finishRequest))["desc"]!;
            if (autoRun > 0) Assert.Equal(tickets.Quantity - index * 3, (long)result["clearTicketsLeft"]!);
            else Assert.Null(result["clearTicketsLeft"]);
            Assert.Equal(index < 5 ? 1 : 0, (int)result["isWin"]!);
            Assert.Equal(index < 5 ? 1000 + (index + 1) * 25 : 1105, (int)result["wzInfo"]!["score"]!);
            Assert.Equal(index < 4 ? 0 : 1, (int)result["wzInfo"]!["rank"]!);
            Assert.Equal(index < 4 ? 0 : 1, (int)result["wzInfo"]!["userCount"]!);
            Assert.Equal(0, (int)result["wzInfo"]!["prevGame"]!);
            Assert.Equal(0, (long)result["wzInfo"]!["gameKey"]!);
            if (index < 5)
            {
                Assert.Contains(result["attachedItemList"]!.AsArray(), row =>
                    (int)row!["value"]! == 222 && (int)row["qty"]! == 45);
                Assert.True((int)result["addPassPoint"]! > 0);
            }
            else
                Assert.Empty(result["attachedItemList"]!.AsArray());
            Assert.True(JsonNode.DeepEquals(result, (await Send(client, attacker.Session, finishRequest))["desc"]));
        }
        Assert.Equal(1, await PlaysForAchievement());
        Assert.Equal(tickets.Quantity - 6, (await Read(admin, attacker.Session)).Items.Single(row => row.ItemType == 301).Quantity);
        var lateAutoFinish = (await Send(client, attacker.Session, firstAutoFinish!))["desc"]!;
        Assert.Equal(tickets.Quantity - 6, (long)lateAutoFinish["clearTicketsLeft"]!);
        Assert.Equal(1105, (int)lateAutoFinish["wzInfo"]!["score"]!);
        Assert.Equal(5, (int)lateAutoFinish["wzInfo"]!["trrCount"]!);

        var rank = Assert.Single((await Send(client, attacker.Session, "GetWarZoneRankingList?seasonID=24&page=1"))["desc"]!["wzRanking"]!.AsArray())!;
        Assert.Equal(firstId, (long)rank["uID"]!);
        Assert.Equal(1105, (int)rank["score"]!);
        Assert.Equal(6, (await Send(client, attacker.Session, "GetWarZoneBattleHistory"))["desc"]!["myHistory"]!.AsArray().Count);
        Assert.Equal(6, (await Send(client, defender.Session, "GetWarZoneBattleHistory"))["desc"]!["opponentHistory"]!.AsArray().Count);
        Assert.Empty((await Send(client, alternate.Session, "GetWarZoneBattleHistory"))["desc"]!["opponentHistory"]!.AsArray());

        var claim = (await Send(client, attacker.Session, "GetWarZonePassReward?step=1&cKey=free-pass"))["desc"]!;
        Assert.Contains(claim["wzPassInfo"]!["rewardStep"]!.AsArray(), node => (int)node! == 1);
        Assert.Single(claim["attachedItemList"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(claim, (await Send(client, attacker.Session, "GetWarZonePassReward?step=1&cKey=free-pass"))["desc"]));

        clock.Now = clock.Now.AddDays(1);
        await Send(client, attacker.Session, lastFinish!);
        Assert.Equal(0, await PlaysForAchievement());
        await Send(client, attacker.Session, "MatchingWarZone?isRematch=0&cKey=tomorrow");
        await Send(client, attacker.Session, $"StartWarZone?deckInfo={attacker.Deck}&teamBuffPreset=1&isRematch=0&cKey=tomorrow");
        var concede = (await Send(client, attacker.Session, "GiveUpWarZone?cKey=tomorrow"))["desc"]!;
        Assert.Equal(1085, (int)concede["wzInfo"]!["score"]!);
        Assert.Equal(1, (int)concede["wzInfo"]!["trrCount"]!);
        Assert.Contains(concede["attachedItemList"]!.AsArray(), row => (int)row!["value"]! == 222 && (int)row["qty"]! == 34);
        Assert.True(JsonNode.DeepEquals(concede, (await Send(client, attacker.Session, "GiveUpWarZone?cKey=tomorrow"))["desc"]));
        Assert.Equal(0, await PlaysForAchievement());

        await Send(client, attacker.Session, "MatchingWarZone?isRematch=0&cKey=season-delayed");
        var pending = (await Send(client, attacker.Session,
            $"StartWarZone?deckInfo={attacker.Deck}&teamBuffPreset=1&isRematch=0&cKey=season-delayed"))["desc"]!;
        clock.Now = DateTimeOffset.FromUnixTimeSeconds(1_798_902_000 + 7200);
        var grace = (await Send(client, attacker.Session, "GetWarZoneInfo"))["desc"]!;
        Assert.Equal(24, (int)grace["operateInfo"]!["seasonID"]!);
        Assert.Equal(7200, (int)grace["operateInfo"]!["rankCalculateTime"]!);
        Assert.Equal((long)pending["gameKey"]!, (long)grace["wzInfo"]!["gameKey"]!);
        await Send(client, attacker.Session, "GetWarZoneRankingList?seasonID=24&page=1");
        var beforeClosing = await Read(admin, attacker.Session);
        Assert.DoesNotContain(MailboxService.List(beforeClosing, clock.Now.ToUnixTimeSeconds()), row =>
            (int?)row?["aID"] == 222 && (int?)row?["aQty"] == 5300);

        clock.Now = clock.Now.AddSeconds(1);
        await Send(client, defender.Session, "GetWarZoneInfo");
        var frozen = Assert.Single((await Send(client, attacker.Session, "GetWarZoneRankingList?seasonID=24&page=1"))["desc"]!["wzRanking"]!.AsArray())!;
        Assert.Equal(1085, (int)frozen["score"]!);
        var mailed = await Read(admin, attacker.Session);
        Assert.Single(MailboxService.List(mailed, clock.Now.ToUnixTimeSeconds()), row =>
            (int?)row?["aID"] == 222 && (int?)row?["aQty"] == 5300);
        Assert.Equal(1085, (int)Saved(mailed, "wzInfo")["prevScore"]!);
        var preview = WarzoneBattleService.DisplayPlayer(mailed, 25, clock.Now.ToUnixTimeSeconds());
        Assert.Equal(24, (int)preview["sID"]!);
        Assert.Equal(1000, (int)preview["score"]!);
        foreach (var field in new[] { "rank", "userCount", "wCount", "lCount", "wsCount", "trrCount", "prevGame", "gameKey", "rCount" })
            Assert.Equal(0, (int)preview[field]!);
        Assert.Equal(1085, (int)preview["prevScore"]!);
        Assert.Equal((long)pending["gameKey"]!, (long)Saved(mailed, "wzInfo")["gameKey"]!);
        Assert.Equal(1085, (int)Saved(mailed, "wzInfo")["score"]!);
        Assert.DoesNotContain(MailboxService.List(await Read(admin, defender.Session), clock.Now.ToUnixTimeSeconds()), row =>
            (int?)row?["aID"] == 222 && (int?)row?["aQty"] == 5300);

        await Send(client, attacker.Session,
            $"FinishWarZone?gameKey={(long)pending["gameKey"]!}&myHeroInfo={Encode($"{attacker.Hero}-100-100")}&opponentHeroInfo={Encode($"{defender.Hero}-100-0")}&clearTime=300");
        var afterLate = Assert.Single((await Send(client, attacker.Session, "GetWarZoneRankingList?seasonID=24&page=1"))["desc"]!["wzRanking"]!.AsArray())!;
        Assert.Equal(1085, (int)afterLate["score"]!);
        Assert.Equal(1, await PlaysForAchievement());
        Assert.Single(MailboxService.List(await Read(admin, attacker.Session), clock.Now.ToUnixTimeSeconds()), row =>
            (int?)row?["aID"] == 222 && (int?)row?["aQty"] == 5300);
    }

    private static void UseDailyAchievementRoster(Account account, int taskId)
    {
        var value = new JsonObject
        {
            ["progressList"] = new JsonArray(new JsonObject { ["achID"] = taskId }),
        }.ToJsonString();
        var progress = account.Progress.SingleOrDefault(row => row.Name == "achievementList");
        if (progress is null)
            account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "achievementList", ValueJson = value });
        else
            progress.ValueJson = value;
    }
}
