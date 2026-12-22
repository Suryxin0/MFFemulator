using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task DailyAchievementUsesSavedMatureRosterWithoutTreatingHistoricalCountsAsCurrent()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        const int achievement = 1019190;
        const string claim = "GetAchievementReward?achievementID=1019190&cKey=mature-daily";
        try
        {
            string token, key;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var login = await Send(client, token, key, "Login?");
                var dimension = login["fInfo"]!.DeepClone();
                var missions = server.Services.GetRequiredService<WarContent>().DimensionMissions;
                dimension["accScore"] = missions[(int)dimension["nextRewardMissioID"]!].RequiredScore;

                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "legacy-daily-fixture", (account, _) =>
                {
                    Store("achievementList", """
                        {"progressList":[{"achID":1019190,"acc":1,"state":2},{"achID":1019160,"acc":1,"state":2},
                        {"achID":1019140,"acc":0,"state":0},{"achID":1019170,"acc":1,"state":1},
                        {"achID":1019200,"acc":0,"state":0},{"achID":990000001,"acc":7,"state":1}],
                        "completeList":[1019190,990000002]}
                        """);
                    Store("fInfo", dimension.ToJsonString());
                    var profile = account.Progress.Single(row => row.Name == "accountInfo");
                    var state = JsonNode.Parse(profile.ValueJson)!;
                    state["sLv"] = 69;
                    state["sExp"] = 1000;
                    profile.ValueJson = state.ToJsonString();
                    return new GameMasterMutation<bool>(true, "");

                    void Store(string name, string value)
                    {
                        var fragment = account.Progress.SingleOrDefault(row => row.Name == name);
                        if (fragment is null) account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = name, ValueJson = value });
                        else fragment.ValueJson = value;
                    }
                });

                var saved = (await Send(client, token, key, "Login?"))["achievementList"]!;
                var progress = saved["progressList"]!.AsArray();
                Assert.Equal(0, (int)Row(progress, achievement)["acc"]!);
                Assert.Equal(0, (int)Row(progress, achievement)["state"]!);
                Assert.DoesNotContain(progress, row => (int?)row?["achID"] == 1011080);
                Assert.DoesNotContain(saved["completeList"]!.AsArray(), id => (int?)id == achievement);

                var dimensionClaim = await Send(client, token, key, "GetFarmingMissionReward?cKey=mature-dimension-reward");
                var live = dimensionClaim["achievement"]!.AsArray();
                Assert.Equal(1, (int)Row(live, 110000)["acc"]!);
                Assert.Equal(1, (int)Row(live, 20110)["acc"]!);
                Assert.Equal(1, (int)Row(live, achievement)["state"]!);
                Assert.True(JsonNode.DeepEquals(dimensionClaim,
                    await Send(client, token, key, "GetFarmingMissionReward?cKey=mature-dimension-reward")));
                var ready = Row((await Send(client, token, key, "GetAchievementList?"))["achievement"]!.AsArray(), achievement);
                Assert.Equal(1, (int)ready["acc"]!);
                Assert.Equal(1, (int)ready["state"]!);

                var reward = await Send(client, token, key, claim);
                Assert.Equal(achievement, (int)reward["completeAchievementID"]!);
                Assert.Equal(69, (int)reward["shieldLevel"]!);
                Assert.Equal(2000, (int)reward["shieldExp"]!);
                Assert.Equal(20, (int)Assert.Single(reward["attachedItemList"]!.AsArray())!["qty"]!);
                Assert.True(JsonNode.DeepEquals(reward, await Send(client, token, key, claim)));
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                var binding = await accounts.ResolveSessionAsync(token);
                var persisted = await accounts.LoadGameAccountAsync(binding!);
                var history = JsonNode.Parse(persisted!.Progress.Single(row => row.Name == "achievementList").ValueJson)!;
                Assert.Equal(7, (int)Row(history["progressList"]!.AsArray(), 990000001)["acc"]!);
                Assert.Contains(history["completeList"]!.AsArray(), id => (int?)id == 990000002);
                Assert.Contains(history["completeList"]!.AsArray(), id => (int?)id == achievement);
            }

            clock.Now = clock.Now.AddDays(1);
            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            var late = await Send(resumed, token, key, claim);
            Assert.False(late.ContainsKey("completeAchievementID"));
            Assert.Empty(late["attachedItemList"]!.AsArray());
            Assert.Equal(2000, (int)late["shieldExp"]!);
            var current = (await Send(resumed, token, key, "GetAchievementList?"))["achievement"]!.AsArray();
            Assert.Equal(0, (int)Row(current, achievement)["state"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static JsonNode Row(JsonArray rows, int id) => Assert.Single(rows, row => (int?)row?["achID"] == id)!;
    }

    [Fact]
    public async Task DailyAchievementCountsDimensionRefreshGoldWhenEpicProgressSettlesEarly()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory, clock: new BattleClock(3));
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "daily-gold-fixture", (account, _) =>
            {
                const string legacy = """
                    {"progressList":[{"achID":1011080,"acc":0,"state":0},{"achID":1011090,"acc":0,"state":0},
                    {"achID":1011050,"acc":0,"state":0},{"achID":1011070,"acc":0,"state":0},{"achID":1011100,"acc":0,"state":0}]}
                    """;
                var fragment = account.Progress.SingleOrDefault(row => row.Name == "achievementList");
                if (fragment is null) account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "achievementList", ValueJson = legacy });
                else fragment.ValueJson = legacy;
                account.Balances.Single(row => row.Resource == "gcoin").Amount = 100_000;
                return new GameMasterMutation<bool>(true, "");
            });

            const string refresh = "ChangeFarmingRewardHero?cKey=daily-gold-dimension-refresh";
            var paid = await Send(client, token, key, refresh);
            Assert.Equal(85_000, (int)paid["coin"]!);
            Assert.True(JsonNode.DeepEquals(paid, await Send(client, token, key, refresh)));
            var progress = (await Send(client, token, key, "GetAchievementList?"))["achievement"]!.AsArray();
            var gold = Assert.Single(progress, row => (int?)row?["achID"] == 1011100)!;
            Assert.Equal(10_000, (int)gold["acc"]!);
            Assert.Equal(1, (int)gold["state"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
