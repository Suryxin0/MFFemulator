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
    public async Task Phase54GiantBossLobbyKeepsPresetHistoryAndUsesTheObservedRaidDay()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-19T14:59:59Z"));
        var slotOne = $"UpdateDeckWorldRaidMulti?updateDeck={Encode("1:1-3-7:1:4,2:3-1-7:0:3")}&cKey=presets-first";
        var slotTwo = $"UpdateDeckWorldRaidMulti?updateDeck={Encode("2::0:0")}&cKey=presets-second";
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "wrmpi", ValueJson = """
                    {"deckList":[{"deckNo":1,"hGIDList":[3,7,1],"dealerIndex":0,"teamBuffPreset":2,"deckExtension":55}],
                     "unknownRoot":{"status":"saved"}}
                    """ });
                return new JsonObject();
            });
            var before = (await Send(http, session, "GetWorldRaidMultiInfo"))["desc"]!;
            Assert.Equal(7, (int)before["dayOfWeek"]!);
            Assert.Equal(55, (int)Deck(before, 1)["deckExtension"]!);
            Assert.Null(before["wrmpi"]!["bonusHeroes"]);

            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER phase54_deck_abort BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'fixture'); END
                    """);
            await Send(http, session, slotOne, HttpStatusCode.BadRequest);
            var failed = (await Send(http, session, "GetWorldRaidMultiInfo"))["desc"]!;
            Assert.True(JsonNode.DeepEquals(before["wrmpi"], failed["wrmpi"]));
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER phase54_deck_abort");

            var saved = (await Send(http, session, slotOne))["desc"]!;
            Assert.Equal(4, (int)Deck(saved, 1)["teamBuffPreset"]!);
            Assert.Equal(55, (int)Deck(saved, 1)["deckExtension"]!);
            Assert.Equal(new[] { 3, 1, 7 }, Deck(saved, 2)["hGIDList"]!.AsArray().Select(row => (int)row!));
            var cleared = (await Send(http, session, slotTwo))["desc"]!;
            Assert.Empty(Deck(cleared, 2)["hGIDList"]!.AsArray());
        }

        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            clock.Now = clock.Now.AddSeconds(1);
            var renew = (await Send(http, session, "RenewData"))["desc"]!;
            Assert.Equal(1, (int)renew["dayOfWeek"]!);
            Assert.Equal("saved", (string)renew["wrmpi"]!["unknownRoot"]!["status"]!);
            var oldReply = (await Send(http, session, slotOne))["desc"]!;
            Assert.Empty(Deck(oldReply, 2)["hGIDList"]!.AsArray());
            var otherId = await accounts.CreateAsync("Second raid lobby");
            await accounts.SelectAsync(otherId);
            var other = await accounts.OpenSelectedGameSessionAsync();
            Assert.Empty((await Send(http, other, "GetWorldRaidMultiInfo"))["desc"]!["wrmpi"]!["deckList"]!.AsArray());
            await accounts.ExecuteAsync(other.Binding, (account, _) =>
            {
                account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "giantBoss", ValueJson = """
                    {"decks":{"1":{"heroes":[3,7,1],"dealer":0,"buffPreset":2,"legacyExt":17}}}
                    """ });
                return new JsonObject();
            });
            var legacy = (await Send(http, other, "GetWorldRaidMultiInfo"))["desc"]!;
            Assert.Equal(2, (int)Deck(legacy, 1)["teamBuffPreset"]!);
            Assert.Equal(17, (int)Deck(legacy, 1)["legacyExt"]!);
            Assert.Equal(2, (await Send(http, other, slotOne))["desc"]!["wrmpi"]!["deckList"]!.AsArray().Count);
            var upgraded = await Read(accounts, other);
            Assert.Equal(17, (int)Saved(upgraded, "giantBoss")["decks"]!["1"]!["legacyExt"]!);
            Assert.Equal(4, (int)Deck(new JsonObject { ["wrmpi"] = Saved(upgraded, "wrmpi") }, 1)["teamBuffPreset"]!);
            await accounts.ResetAsync(otherId);
            await Send(http, other, slotOne, HttpStatusCode.Unauthorized);
            var reset = await accounts.OpenSelectedGameSessionAsync();
            Assert.Empty((await Send(http, reset, "GetWorldRaidMultiInfo"))["desc"]!["wrmpi"]!["deckList"]!.AsArray());
            Assert.Equal(55, (int)Deck((await Send(http, session, "GetWorldRaidMultiInfo"))["desc"]!, 1)["deckExtension"]!);
        }
    }

    private static JsonNode Deck(JsonNode desc, int number) =>
        Assert.Single(desc["wrmpi"]!["deckList"]!.AsArray(), row => (int?)row?["deckNo"] == number)!;
}
