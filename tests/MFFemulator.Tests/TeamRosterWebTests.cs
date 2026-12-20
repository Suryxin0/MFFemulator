using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task ChoosingARepresentativeHeroClearsTheSpecialIconAndReplaysWithoutRevertingTheProfile()
    {
        const int icon = 8150;
        const long hero = 1061000126;
        const int uniform = 10100001;
        const long alternate = 1011000126;
        const string firstHero = "SetRepHero?hi=1061000126&cKey=hero-first";
        const string finalHero = "SetRepHero?hi=1011000126&cKey=hero-latest";
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string token, key;
            JsonObject first, latest;
            JsonArray originalDeck;
            int originalChanges;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "representative-icon-test",
                    (account, _) =>
                    {
                        var saved = account.Progress.SingleOrDefault(row => row.Name == "repIconList");
                        var icons = saved is null ? new JsonArray() : JsonNode.Parse(saved.ValueJson)!.AsArray();
                        if (!icons.Any(row => (int?)row == icon)) icons.Add(icon);
                        if (saved is null)
                            account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "repIconList", ValueJson = icons.ToJsonString() });
                        else saved.ValueJson = icons.ToJsonString();
                        var uniforms = account.Progress.SingleOrDefault(row => row.Name == "costumeInfo");
                        var owned = uniforms is null ? new JsonArray() : JsonNode.Parse(uniforms.ValueJson)!.AsArray();
                        if (!owned.Any(row => (int?)row?["cosID"] == uniform))
                            owned.Add(new JsonObject { ["gid"] = 1, ["cosGID"] = uniform, ["cosID"] = uniform, ["cosGrade"] = 1,
                                ["cosExp"] = 0, ["cosOpts"] = "", ["equipYN"] = 0 });
                        if (uniforms is null)
                            account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "costumeInfo", ValueJson = owned.ToJsonString() });
                        else uniforms.ValueJson = owned.ToJsonString();
                        return new GameMasterMutation<bool>(true, "");
                    });
                var original = (await Send(client, token, key, "Login?"))["accountInfo"]!;
                originalChanges = (int)original["rhdcc"]!;
                originalDeck = original["heroID"]!.AsArray();

                const string selectIcon = "SetRepIcon?itemId=8150&cKey=icon-first";
                var selected = await Send(client, token, key, selectIcon);
                Assert.Equal(icon, (int)selected["repIconId"]!);
                first = await Send(client, token, key, firstHero);
                Assert.Equal(hero, (long)first["repHeroId"]!);
                Assert.Equal(0, (int)first["repIconId"]!);

                await Send(client, token, key, selectIcon.Replace("icon-first", "icon-later"));
                Assert.True(JsonNode.DeepEquals(first, await Send(client, token, key, firstHero)));
                var afterRetry = await Send(client, token, key, "Login?");
                Assert.Equal(icon, (int)afterRetry["accountInfo"]!["repIconId"]!);
                latest = await Send(client, token, key, finalHero);
                Assert.Equal(0, (int)latest["repIconId"]!);
                Assert.Equal(alternate, (long)latest["repHeroId"]!);
            }

            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            Assert.True(JsonNode.DeepEquals(latest, await Send(resumed, token, key, finalHero)));
            var login = await Send(resumed, token, key, "Login?");
            Assert.Equal(0, (int)login["accountInfo"]!["repIconId"]!);
            Assert.Equal(alternate, (long)login["accountInfo"]!["repHeroId"]!);
            Assert.True(JsonNode.DeepEquals(originalDeck, login["accountInfo"]!["heroID"]));
            Assert.Contains(login["heroList"]!.AsArray(), row => (long?)row?["id"] == hero);
            Assert.DoesNotContain(login["heroList"]!.AsArray(), row => (long?)row?["id"] == alternate);
            Assert.Equal(0, (int)Assert.Single(login["costumeInfo"]!.AsArray(), row => (int?)row?["cosID"] == uniform)!["equipYN"]!);
            Assert.Equal(originalChanges, (int)login["accountInfo"]!["rhdcc"]!);
            Assert.Contains(login["repIconList"]!.AsArray(), row => (int?)row == icon);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task WorldBossDeckRepliesIdentifyTheirNestedGroupAndKeepEachGroupsDeckAcrossRestart()
    {
        const int firstGroup = 1001;
        const int secondGroup = 1002;
        const int firstRaid = 100000;
        const int secondRaid = 200000;
        const string firstRequest = "ChangeBossRaidDeck?raidGID=1001&heroGID1=3,0,0&cKey=raid-deck-first";
        const string secondRequest = "ChangeBossRaidDeck?raidGID=1002&heroGID1=2,0,0&cKey=raid-deck-second-group";
        const string updatedRequest = "ChangeBossRaidDeck?raidGID=1001&heroGID1=1,0,0&heroGID5=2,0,0" +
            "&hheroGID5=3,0,0,0,0&dealerIndex=0,0,0,0,1&teamBuffPreset=0,0,0,0,2&cKey=raid-deck-updated";
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string token, key;
            JsonObject first, second, updated;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var lobby = await Send(client, token, key, "GetBossRaidInfo?");
                Assert.Equal(firstRaid, (int)Raid(lobby, firstRaid)["rID"]!);
                Assert.Equal(secondRaid, (int)Raid(lobby, secondRaid)["rID"]!);
                Assert.Null(lobby["deckList"]);

                first = await Send(client, token, key, firstRequest);
                var firstRows = AssertDeckGroup(first, firstGroup);
                Assert.Equal(3, (int)firstRows[0]!["hSlots"]![0]!);
                second = await Send(client, token, key, secondRequest);
                var secondRows = AssertDeckGroup(second, secondGroup);
                Assert.Equal(2, (int)secondRows[0]!["hSlots"]![0]!);
                updated = await Send(client, token, key, updatedRequest);
                var updatedRows = AssertDeckGroup(updated, firstGroup);
                Assert.Equal(1, (int)updatedRows[0]!["hSlots"]![0]!);
                Assert.Equal(2, (int)updatedRows[4]!["hSlots"]![0]!);
                Assert.Equal(3, (int)updatedRows[4]!["hhSlots"]![0]!);
                Assert.Equal(1, (int)updatedRows[4]!["dealerIndex"]!);
                Assert.Equal(2, (int)updatedRows[4]!["teamBuffPreset"]!);

                var entered = await Send(client, token, key, $"EnterBossRaid?rID={firstRaid}");
                AssertDeckGroup(entered, firstGroup);
                Assert.True(JsonNode.DeepEquals(updated["deckList"], entered["deckList"]));
            }

            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            Assert.True(JsonNode.DeepEquals(first, await Send(resumed, token, key, firstRequest)));
            var firstEntry = await Send(resumed, token, key, $"EnterBossRaid?rID={firstRaid}");
            AssertDeckGroup(firstEntry, firstGroup);
            Assert.True(JsonNode.DeepEquals(updated["deckList"], firstEntry["deckList"]));
            var secondEntry = await Send(resumed, token, key, $"EnterBossRaid?rID={secondRaid}");
            AssertDeckGroup(secondEntry, secondGroup);
            Assert.True(JsonNode.DeepEquals(second["deckList"], secondEntry["deckList"]));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static JsonArray AssertDeckGroup(JsonObject reply, int group)
        {
            Assert.Equal(group, (int)reply["raidGID"]!);
            Assert.Equal(group, (int)reply["deckList"]!["raidGID"]!);
            var rows = reply["deckList"]!["deckInfo"]!.AsArray();
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, rows.Select(row => (int)row!["deckNo"]!));
            return rows;
        }
    }
}
