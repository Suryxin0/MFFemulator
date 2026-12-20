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
    public async Task GiantBossPersistsBatchedDecksAcrossDayAndRestartWithoutApplyingLateReplay()
    {
        var clock = new FixedClock(new(2026, 12, 19, 14, 59, 59, TimeSpan.Zero));
        using var fixture = await Fixture.Create();
        long accountId;
        string initial;

        await using (var server = fixture.Start(clock))
        {
            using var client = server.CreateClient();
            var admin = Admin(server);
            accountId = await admin.CreateAsync("Giant Boss first player");
            var otherId = await admin.CreateAsync("Giant Boss other player");
            await admin.SelectAsync(accountId);
            var session = await admin.OpenSelectedGameSessionAsync();

            var lobby = (await Send(client, session, "GetWorldRaidMultiInfo"))["desc"]!;
            Assert.Equal(7, (int)lobby["dayOfWeek"]!);
            Assert.Empty(lobby["wrmpi"]!["deckList"]!.AsArray());
            Assert.DoesNotContain((await Read(admin, session)).Progress, row => row.Name == "giantBoss");

            var account = await Read(admin, session);
            var heroes = account.Characters.Select(hero => (int)JsonNode.Parse(hero.DetailsJson)!["gid"]!).Distinct().Take(3).ToArray();
            Assert.Equal(3, heroes.Length);
            initial = GiantBossDeckWire($"0:{string.Join('-', heroes)}:1:2,1:0-0-0:0:0", "first-decks");
            var receipt = (await Send(client, session, initial))["desc"]!["wrmpi"]!["deckList"]!.AsArray();
            Assert.Equal(2, receipt.Count);
            Assert.Equal(0, (int)receipt[0]!["deckNo"]!);
            Assert.Equal(heroes, receipt[0]!["hGIDList"]!.AsArray().Select(hero => (int)hero!));
            Assert.Equal(1, (int)receipt[0]!["dealerIndex"]!);
            Assert.Equal(2, (int)receipt[0]!["teamBuffPreset"]!);

            await Send(client, session, GiantBossDeckWire("0::-1:0", "clear-first"));
            await admin.SelectAsync(otherId);
            var other = await admin.OpenSelectedGameSessionAsync();
            Assert.Empty((await Send(client, other, "GetWorldRaidMultiInfo"))["desc"]!["wrmpi"]!["deckList"]!.AsArray());
            await Send(client, other, GiantBossDeckWire("2:0-0-0:0:0", "first-decks"));
            await admin.SelectAsync(accountId);
        }

        clock.Now = clock.Now.AddSeconds(1);
        await using var restarted = fixture.Start(clock);
        using var resumed = restarted.CreateClient();
        var active = Admin(restarted);
        var reopened = await active.OpenSelectedGameSessionAsync();
        var replay = (await Send(resumed, reopened, initial))["desc"]!;
        Assert.Equal(1, (int)replay["dayOfWeek"]!);
        var decks = replay["wrmpi"]!["deckList"]!.AsArray();
        Assert.Equal(2, decks.Count);
        Assert.Empty(decks[0]!["hGIDList"]!.AsArray());
        Assert.Equal(-1, (int)decks[0]!["dealerIndex"]!);
        Assert.Equal(1, (int)decks[1]!["deckNo"]!);
        var renewed = (await Send(resumed, reopened, "RenewData"))["desc"]!;
        Assert.True(JsonNode.DeepEquals(replay["wrmpi"], renewed["wrmpi"]));

        await active.ResetAsync(accountId);
        await active.SelectAsync(accountId);
        var reset = await active.OpenSelectedGameSessionAsync();
        Assert.Empty((await Send(resumed, reset, "GetWorldRaidMultiInfo"))["desc"]!["wrmpi"]!["deckList"]!.AsArray());
        Assert.Equal(2, (await Send(resumed, reset, initial))["desc"]!["wrmpi"]!["deckList"]!.AsArray().Count);
    }

    [Fact]
    public async Task GiantBossDeckAndReceiptRollBackTogetherAndBattleRequestsLeaveBalancesAlone()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var client = server.CreateClient();
        var admin = Admin(server);
        await admin.SelectAsync(await admin.CreateAsync("Giant Boss rollback"));
        var session = await admin.OpenSelectedGameSessionAsync();
        var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER giant_boss_receipt_fixture_failure BEFORE INSERT ON HeroGrowthReceipts
                BEGIN SELECT RAISE(ABORT, 'giant boss deck fixture failure'); END
                """);

        var request = GiantBossDeckWire("0:0-0-0:0:0", "retry");
        await Send(client, session, request, status: HttpStatusCode.BadRequest);
        var before = await Read(admin, session);
        Assert.DoesNotContain(before.Progress, row => row.Name == "giantBoss");
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER giant_boss_receipt_fixture_failure");

        Assert.Single((await Send(client, session, request))["desc"]!["wrmpi"]!["deckList"]!.AsArray());
        await Send(client, session, "StartWorldRaidMulti?raidID=1010100&roomNo=1", error: 1);
        await Send(client, session, "FinishWorldRaidMulti?gameKey=1&finishType=1&clearTime=10", error: 1);
        Assert.Equal(CurrencyChanges.Project(before).ToJsonString(), CurrencyChanges.Project(await Read(admin, session)).ToJsonString());
    }

    private static string GiantBossDeckWire(string decks, string key) =>
        $"UpdateDeckWorldRaidMulti?updateDeck={Encode(decks)}&cKey={key}";
}
