using System.Text;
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
    public async Task WarzoneUsesTheTargetScheduleAndKeepsEachAccountsDeckAcrossRestart()
    {
        var clock = new FixedClock(new(2026, 12, 20, 3, 0, 0, TimeSpan.Zero));
        using var fixture = await Fixture.Create();
        long firstId;
        long otherId;
        string request;
        string[] savedSlots;
        JsonObject receipt;

        await using (var server = fixture.Start(clock))
        {
            using var client = server.CreateClient();
            var admin = Admin(server);
            firstId = await admin.CreateAsync("Otherworld deck");
            otherId = await admin.CreateAsync("Otherworld second player");
            await admin.SelectAsync(firstId);
            var session = await admin.OpenSelectedGameSessionAsync();
            var lobby = (await Send(client, session, "GetWarZoneInfo"))["desc"]!;
            Assert.Equal(24, (int)lobby["operateInfo"]!["seasonID"]!);
            Assert.Equal(24, (int)lobby["operateInfo"]!["fieldID"]!);
            Assert.Equal(1_794_063_600, (long)lobby["operateInfo"]!["startTime"]!);
            Assert.Equal(1_798_902_000, (long)lobby["operateInfo"]!["endTime"]!);
            Assert.Equal(7200, (int)lobby["operateInfo"]!["rankCalculateTime"]!);
            Assert.Equal(0, (int)lobby["wzInfo"]!["sID"]!);
            Assert.Empty(lobby["wzInfo"]!["defaultDeck"]!.AsArray());
            var fresh = await Read(admin, session);
            Assert.DoesNotContain(fresh.Progress, row => row.Name == WarzoneService.PlayerField);

            var heroes = fresh.Characters.Select(row => (int)JsonNode.Parse(row.DetailsJson)!["gid"]!).Take(5).ToArray();
            savedSlots = heroes.Select((hero, position) => new WarzoneDeckSlot(hero, position, 4 - position, 0).Save()).ToArray();
            request = $"SaveWarZoneDeck?deckInfo={Data(string.Join(',', savedSlots))}&teamBuffPreset=2&cKey=otherworld-deck";
            var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER warzone_deck_fixture_failure BEFORE INSERT ON HeroGrowthReceipts
                    BEGIN SELECT RAISE(ABORT, 'warzone deck fixture failure'); END
                    """);
            await Send(client, session, request, status: System.Net.HttpStatusCode.BadRequest);
            Assert.DoesNotContain((await Read(admin, session)).Progress, row => row.Name == WarzoneService.PlayerField);
            await using (var db = await dbFactory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER warzone_deck_fixture_failure");

            receipt = await Send(client, session, request);
            Assert.Equal(savedSlots, receipt["desc"]!["deckInfo"]!.AsArray().Select(row => (string)row!));
            var sync = (await Send(client, session, "SyncData?"))["desc"]!;
            Assert.True(JsonNode.DeepEquals(lobby["operateInfo"], sync["operateInfo"]));
            Assert.Equal(0, (int)sync["wzInfo"]!["sID"]!);
            Assert.Equal(savedSlots, sync["wzInfo"]!["defaultDeck"]!.AsArray().Select(row => (string)row!));
            var shops = (await Send(client, session, "GetWarZoneGoodsList"))["desc"]!;
            Assert.Empty(shops["warZoneShopBuffList"]!.AsArray());
            Assert.Equal(2, (int)shops["wzInfo"]!["teamBuffPreset"]!);

            await admin.SelectAsync(otherId);
            var other = await admin.OpenSelectedGameSessionAsync();
            var otherLobby = (await Send(client, other, "GetWarZoneInfo"))["desc"]!;
            Assert.Empty(otherLobby["wzInfo"]!["defaultDeck"]!.AsArray());
            await admin.SelectAsync(firstId);
        }

        await using (var restarted = fixture.Start(clock))
        {
            using var client = restarted.CreateClient();
            var session = await Admin(restarted).OpenSelectedGameSessionAsync();
            var lobby = (await Send(client, session, "GetWarZoneInfo"))["desc"]!;
            Assert.Equal(savedSlots, lobby["wzInfo"]!["defaultDeck"]!.AsArray().Select(row => (string)row!));
            Assert.Equal(2, (int)lobby["wzInfo"]!["teamBuffPreset"]!);
            Assert.True(JsonNode.DeepEquals(receipt, await Send(client, session, request)));
        }
    }

    private static string Data(string value) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
}
