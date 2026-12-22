using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.ZombieSurvival;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task ZombieSeasonUsesRealScoresAndClaimsObjectivesAndRankPrizesOnceAcrossRestart()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string aToken, aKey, aHeroes, oldFinish, claimRequest;
            JsonObject settled;
            var oldSeason = ZombieSeason.At(clock.Now.ToUnixTimeSeconds());
            await using (var server = new WarServer(directory, clock: clock))
            using (var player = server.CreateClient())
            {
                (aToken, aKey) = await CreateAccountAsync(server, player);
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var secondId = await admin.CreateAsync("Second local player");
                await admin.SelectAsync(secondId);
                var b = await admin.OpenSelectedGameSessionAsync();
                var gm = server.Services.GetRequiredService<GameMasterService>();
                var store = server.Services.GetRequiredService<IGameMasterStore>();

                async Task<string> Team(long id, bool seedUnlock = false)
                {
                    var groups = await store.ExecuteManagementAsync(id, "zombie-season-test", (account, _) =>
                    {
                        if (seedUnlock)
                        {
                            var progress = account.Progress.Single(row => row.Name == "stagePlayInfo");
                            var clears = JsonNode.Parse(progress.ValueJson)!;
                            clears["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 3311001, ["cc"] = 1, ["br"] = 3 });
                            progress.ValueJson = clears.ToJsonString();
                        }
                        var firstHero = account.Characters.First();
                        var details = JsonNode.Parse(firstHero.DetailsJson)!;
                        details["aLv"] = 2;
                        firstHero.DetailsJson = details.ToJsonString();
                        var team = string.Join(',', account.Characters.Take(5)
                            .Select(row => (int)JsonNode.Parse(row.DetailsJson)!["gid"]!));
                        return new GameMasterMutation<string>(team, "");
                    });
                    return Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(groups)));
                }

                aHeroes = await Team(1);
                var bHeroes = await Team(secondId, seedUnlock: true);
                var initial = await Send(player, aToken, aKey, "ZombieSurvivalInfo?cKey=zombie-info");
                Assert.Equal(oldSeason.Id, (int)initial["currentSeasonID"]!);
                Assert.Equal(0, (int)initial["topClearStep"]!);
                var bossLobby = await Send(player, aToken, aKey, "GetBossRaidInfo?");
                Assert.Equal(0, (int)Raid(bossLobby, 1104001)["isActive"]!);
                var worldBossTeam = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes("3,0,0")));
                async Task<JsonObject> ClearBoss(int raid, int type, int attempt, bool challenge = false)
                {
                    var startBoss = await Send(player, aToken, aKey, $"StartWorldBossRaid?rID={raid}&rType={type}" +
                        $"&heroes={worldBossTeam}&challengeMode={(challenge ? 1 : 0)}&cKey=zombie-unlock-{raid}-{attempt}");
                    return await Send(player, aToken, aKey,
                        $"FinishWorldBossRaid?gameKey={startBoss["gameKey"]}&finishType=1&clearTime=39");
                }
                var normalBoss = await ClearBoss(1001000, 1, 1);
                Assert.Equal(1, (int)Raid(normalBoss, 1002001)["isActive"]!);
                for (var attempt = 1; attempt <= 5; attempt++)
                    await ClearBoss(1002001, 2, attempt, challenge: true);
                var claimedMission = await Send(player, aToken, aKey,
                    "CompleteBossRaidAchievement?raidID=1104001&type=0&cKey=zombie-unlock-knull");
                Assert.Equal(1, (int)Raid(claimedMission, 1104001)["isActive"]!);
                await ClearBoss(1104001, 4, 1);
                var clearsAfterBoss = (await Send(player, aToken, aKey, "Login?"))["stagePlayInfo"]!["stageClearInfo"]!.AsArray();
                Assert.Contains(clearsAfterBoss, row => (int?)row?["id"] == 3311001 && (int?)row?["cc"] == 1);

                var bStart = await Send(player, b.Binding.Token, b.PacketKey,
                    $"StartZombieSurvival?step=3&playHeros={bHeroes}&autoRunCount=0&cKey=zombie-b");
                var oneSurvivor = await Send(player, b.Binding.Token, b.PacketKey, $"FinishZombieSurvival?step=3&gameKey={bStart["gameKey"]}" +
                    "&aliveHeroCount=1&normalKill=10&largeKill=1&eliteKill=0");
                Assert.Contains(oneSurvivor["achievement"]!.AsArray(), row => (int?)row?["achID"] == 57301010 && (int?)row["acc"] == 0);
                await admin.ResetAsync(secondId);
                Assert.Empty((await Send(player, aToken, aKey, "ZombieSurvivalRankList?"))["rankInfoList"]!.AsArray());
                b = await admin.OpenSelectedGameSessionAsync();
                bHeroes = await Team(secondId, seedUnlock: true);
                var newB = await Send(player, b.Binding.Token, b.PacketKey,
                    $"StartZombieSurvival?step=1&playHeros={bHeroes}&autoRunCount=0&cKey=zombie-b");
                var threeSurvivors = await Send(player, b.Binding.Token, b.PacketKey,
                    $"FinishZombieSurvival?step=1&gameKey={newB["gameKey"]}&aliveHeroCount=3&normalKill=10&largeKill=1&eliteKill=0");
                Assert.Contains(threeSurvivors["achievement"]!.AsArray(), row =>
                    (int?)row?["achID"] == 57301010 && (int?)row["state"] == 1);

                var ticket = Assert.Single((await gm.ReadAccountAsync(1))!.Items, row => row.ItemType == 301);
                var startRequest = $"StartZombieSurvival?step=3&playHeros={aHeroes}&autoRunCount=1" +
                    $"&autoRunClearTicketISN={ticket.InstanceId}&cKey=zombie-a";
                var start = await Send(player, aToken, aKey, startRequest);
                Assert.True(JsonNode.DeepEquals(start, await Send(player, aToken, aKey, startRequest)));
                oldFinish = $"FinishZombieSurvival?step=3&gameKey={start["gameKey"]}&aliveHeroCount=4&normalKill=183" +
                    "&largeKill=21&eliteKill=2";
                settled = await Send(player, aToken, aKey, oldFinish);
                Assert.Equal(18_909, (int)settled["score"]!);
                Assert.True((bool)settled["topScore"]!);
                Assert.Equal(206, (int)settled["killCount"]!);
                Assert.Equal(ticket.Quantity - 3, (long)settled["ticketInfo"]!["qty"]!);
                Assert.Equal(3, settled["achievement"]!.AsArray().Count(row => (int?)row?["state"] == 1));
                Assert.True(JsonNode.DeepEquals(settled, await Send(player, aToken, aKey, oldFinish)));
                var aAchievements = (await Send(player, aToken, aKey, "GetAchievementList?"))["achievement"]!.AsArray();
                var bAchievements = (await Send(player, b.Binding.Token, b.PacketKey, "GetAchievementList?"))["achievement"]!.AsArray();
                Assert.Equal(1, (int)Assert.Single(aAchievements, row => (int?)row?["achID"] == 35080910)!["acc"]!);
                Assert.Equal(1, (int)Assert.Single(bAchievements, row => (int?)row?["achID"] == 35080910)!["acc"]!);
                await store.ExecuteManagementAsync(1, "zombie-profile-test", (account, _) =>
                {
                    var progress = account.Progress.Single(row => row.Name == "accountInfo");
                    var profile = JsonNode.Parse(progress.ValueJson)!;
                    profile["repIconId"] = 8347;
                    progress.ValueJson = profile.ToJsonString();
                    return new GameMasterMutation<bool>(true, "");
                });
                var list = (await Send(player, aToken, aKey, "ZombieSurvivalRankList?"))["rankInfoList"]!.AsArray();
                Assert.Equal(new[] { 1L, secondId }, list.Select(row => (long)row!["uID"]!));
                Assert.Equal(8347, (int)list[0]!["repIconId"]!);
                Assert.Equal("Agent1", Encoding.UTF8.GetString(Convert.FromBase64String((string)list[0]!["nickName"]!)));
                Assert.Equal((int)threeSurvivors["score"]!, (int)list[1]!["seasonScore"]!);
                var rankCard = await Send(player, aToken, aKey, "ZombieSurvivalRankUserInfo?targetUID=1");
                Assert.All(rankCard["zombieSurvivalHeroList"]!.AsArray(), row => Assert.True((int?)row?["grade"] > 0));
                Assert.Equal(2, (int)rankCard["zombieSurvivalHeroList"]![0]!["awakenLevel"]!);

                claimRequest = "GetZombieSurvivalAchievementRewardAll?cKey=zombie-claim";
                var claim = await Send(player, aToken, aKey, claimRequest);
                Assert.Equal("57301010,57301060,57312010", (string)claim["completeAchievementIDlist"]!);
                Assert.True(JsonNode.DeepEquals(claim, await Send(player, aToken, aKey, claimRequest)));
                Assert.Equal(40, (await gm.ReadAccountAsync(1))!.Items.Where(row => row.ItemId == 292).Sum(row => row.Quantity));
            }

            clock.Now = DateTimeOffset.FromUnixTimeSeconds(oldSeason.NextOpening);
            await using var restart = new WarServer(directory, clock: clock);
            using var resumed = restart.CreateClient();
            Assert.True(JsonNode.DeepEquals(settled, await Send(resumed, aToken, aKey, oldFinish)));
            var newInfo = await Send(resumed, aToken, aKey, "ZombieSurvivalInfo?cKey=zombie-next-season");
            Assert.NotEqual(oldSeason.Id, (int)newInfo["currentSeasonID"]!);
            Assert.Equal(1, (int)newInfo["seasonReward"]!["rank"]!);
            Assert.Equal(1, (int)newInfo["seasonReward"]!["rewardId"]!);
            Assert.Equal(0, (int)newInfo["myRankInfo"]!["score"]!);
            Assert.Equal(3, (int)newInfo["topClearStep"]!);
            Assert.True(JsonNode.DeepEquals(newInfo, await Send(resumed, aToken, aKey, "ZombieSurvivalInfo?cKey=zombie-next-season")));
            var latest = await Send(resumed, aToken, aKey, "ZombieSurvivalInfo?cKey=zombie-next-season-fresh");
            Assert.Equal(0, (int)latest["seasonReward"]!["rewardId"]!);
            Assert.Equal(newInfo["unreadMailCount"]!.ToJsonString(), latest["unreadMailCount"]!.ToJsonString());
            await Send(resumed, aToken, aKey, "AcquireMailItems?category=2&includeEnergy=1&cKey=zombie-claim-rank-mail");
            var renewed = restart.Services.GetRequiredService<GameMasterService>();
            Assert.Equal(1040, (await renewed.ReadAccountAsync(1))!.Items.Where(row => row.ItemId == 292).Sum(row => row.Quantity));
            await Send(resumed, aToken, aKey, "BuyGoods?goodsID=510003&purchseQty=1&cKey=zombie-shop-reward");
            Assert.Equal(790, (await renewed.ReadAccountAsync(1))!.Items.Where(row => row.ItemId == 292).Sum(row => row.Quantity));
            var objectives = (await Send(resumed, aToken, aKey, "GetAchievementList?"))["achievement"]!.AsArray();
            Assert.Equal(0, (int)Assert.Single(objectives, row => (int?)row?["achID"] == 57301060)!["acc"]!);
            Assert.Equal(1, (int)Assert.Single(objectives, row => (int?)row?["achID"] == 35080910)!["acc"]!);

            var startNext = await Send(resumed, aToken, aKey, $"StartZombieSurvival?step=1&playHeros={aHeroes}&cKey=zombie-next-start");
            var lowResult = await Send(resumed, aToken, aKey, $"FinishZombieSurvival?step=1&gameKey={startNext["gameKey"]}" +
                "&aliveHeroCount=1&normalKill=10&largeKill=0&eliteKill=0");
            Assert.False((bool)lowResult["topScore"]!);
            var records = (await Send(resumed, aToken, aKey, "ZombieSurvivalRankUserInfo?targetUID=1"))["playInfo"]!;
            Assert.Equal(18_909, (int)records["topScore"]!);
            Assert.Equal(3, (int)records["topClearStep"]!);
            Assert.Equal((int)lowResult["score"]!, (int)records["seasonScore"]!);
            Assert.Equal(1, (int)records["seasonStep"]!);
            var afterLowClear = await Send(resumed, aToken, aKey, "ZombieSurvivalInfo?cKey=zombie-after-low-clear");
            Assert.Equal(3, (int)afterLowClear["topClearStep"]!);
            Assert.Equal(1, (int)afterLowClear["myRankInfo"]!["step"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
