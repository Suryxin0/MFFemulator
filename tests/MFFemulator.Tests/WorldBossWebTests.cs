using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.WorldBoss;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task WorldBossProximaRewardsSupportRecruitmentAndNativeGrowthAcrossRestarts()
    {
        const int group = 69;
        const int fragment = 1000069;
        const int heroId = 1006901;
        const int rankedHeroId = 1006902;
        const int normal = 101000;
        const int ultimate = 102001;
        const int scroll = 1020005;
        const int antimatter = 1070001;
        const int advancedAntimatter = 1070002;
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string token, key, recruit, level, compose, rank, mastery;
            JsonObject recruited, leveled, composed, ranked, mastered;
            long initialAgentExp, scrollBalance;
            await using (var server = new WarServer(directory, draw: count => count - 1, clock: clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var initial = await Send(client, token, key, "Login?");
                var teams = initial["heroList"]!.AsArray().Take(2)
                    .Select(hero => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes($"{hero!["gid"]},0,0"))))
                    .ToArray();
                var stages = new[] { normal, ultimate };
                long serial = 0;
                for (var i = 0; i < stages.Length; i++)
                {
                    var raid = stages[i];
                    var start = await Send(client, token, key,
                        $"StartWorldBossRaid?rID={raid}&heroes={teams[i]}&helper=&cKey=proxima-start-{raid}");
                    var win = await Send(client, token, key,
                        $"FinishWorldBossRaid?gameKey={start["gameKey"]}&finishType=1&cKey=proxima-finish-{raid}");
                    Assert.Equal(1, (int)Raid(win, ultimate)["isActive"]!);
                    var rewards = win["rewardList"]!["cReward"]!;
                    Assert.Equal(5, (int)Assert.Single(rewards["attachedItemList"]!.AsArray(),
                        row => (int?)row?["value"] == fragment)!["qty"]!);
                    var stack = Assert.Single(rewards["updateItemList"]!.AsArray(), row => (int?)row?["id"] == fragment)!;
                    Assert.Equal(5L * (i + 1), (long)stack["qty"]!);
                    serial = (long)stack["isn"]!;
                }

                var before = await Send(client, token, key, "Login?");
                initialAgentExp = (long)before["aro"]!["agge"]!;
                recruit = $"UseItem?itemType=100&isn={serial}&heroGroupID={group}&cKey=proxima-recruit";
                recruited = await Send(client, token, key, recruit);
                Assert.Equal(heroId, (int)recruited["id"]!);
                Assert.Equal(group, (int)recruited["gid"]!);
                Assert.Equal(1, (int)recruited["grade"]!);
                Assert.Equal(1, (int)recruited["lv"]!);
                Assert.Equal(40, (int)recruited["mLv"]!);
                Assert.Equal(new[] { 100690101, 100690201 }, recruited["skill"]!.AsArray().Select(skill => (int)skill!));
                Assert.Equal(4, recruited["equipments"]!.AsArray().Count);
                Assert.Equal(0L, (long)recruited["itemQty"]!);
                Assert.Equal(initialAgentExp + 735, (long)recruited["aro"]!["agge"]!);
            }

            await using (var server = new WarServer(directory, draw: count => count - 1, clock: clock))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(recruited, await Send(client, token, key, recruit)));
                var login = await Send(client, token, key, "Login?");
                Assert.Single(login["heroList"]!.AsArray(), hero => (int?)hero?["id"] == heroId);
                Assert.DoesNotContain(login["inventory"]!.AsArray(), item => (int?)item?["id"] == fragment);
                Assert.Equal(initialAgentExp + 735, (long)login["aro"]!["agge"]!);

                // Battle outcomes are simulated; the growth materials come from the battle reward transactions.
                var team = Encode($"{login["heroList"]!.AsArray().First(hero => (int?)hero?["gid"] != group)!["gid"]},0,0");
                for (var day = 1; day <= 3; day++)
                {
                    clock.Now = clock.Now.AddDays(1);
                    var started = await Send(client, token, key,
                        $"StartWorldBossRaid?rID={ultimate}&heroes={team}&helper=&cKey=proxima-growth-start-{day}");
                    var finish = await Send(client, token, key,
                        $"FinishWorldBossRaid?gameKey={started["gameKey"]}&finishType=1&cKey=proxima-growth-finish-{day}");
                    Assert.Contains(finish["rewardList"]!["cReward"]!["attachedItemList"]!.AsArray(),
                        item => (int?)item?["value"] == fragment && (int?)item?["qty"] == 5);
                }

                var inventory = (await Send(client, token, key, "Login?"))["inventory"]!.AsArray();
                var fragments = Assert.Single(inventory, item => (int?)item?["id"] == fragment)!;
                var scrolls = Assert.Single(inventory, item => (int?)item?["id"] == scroll)!;
                var antimatterStack = Assert.Single(inventory, item => (int?)item?["id"] == antimatter)!;
                Assert.Equal(15, (int)fragments["qty"]!);
                var fragmentSerial = (long)fragments["isn"]!;
                scrollBalance = (long)scrolls["qty"]! - 100;
                Assert.True(scrollBalance >= 0);

                level = $"T2UseHeroMap?heroGroupID={group}&cnt=5&data={Encode($"{fragmentSerial}-5")}&cKey=proxima-level";
                leveled = await Send(client, token, key, level);
                var hero = Assert.Single(leveled["hero"]!.AsArray())!;
                Assert.Equal(21, (int)hero["lv"]!);
                Assert.Equal(20_136, (long)hero["exp"]!);
                Assert.Equal(10, (long)Assert.Single(leveled["item"]!.AsArray())!["qty"]!);
                var equipment = server.Services.GetRequiredService<HeroClosureContent>().NativeAutomaticEquipment;
                Assert.All(hero["equipments"]!.AsArray(), gear =>
                    Assert.True(equipment[(int)gear!["id"]!].Rank > 0));

                compose = $"T2UpgradeHeroMap?targetItemId={advancedAntimatter}&isn={antimatterStack["isn"]}&qty=6&cKey=proxima-antimatter";
                composed = await Send(client, token, key, compose);
                Assert.Equal((long)antimatterStack["qty"]! - 300, (long)composed["qty"]!);
                var rankMaterial = Assert.Single(composed["updateItemList"]!.AsArray())!;
                Assert.Equal(advancedAntimatter, (int)rankMaterial["id"]!);
                Assert.Equal(6, (long)rankMaterial["qty"]!);

                rank = $"EvolveHeroMulti?heroGroupID={group}&targetGrade=2&materialISNList={Encode(rankMaterial["isn"]!.ToString())}&cKey=proxima-rank";
                ranked = await Send(client, token, key, rank);
                Assert.Equal(rankedHeroId, (int)ranked["id"]!);
                Assert.Equal(2, (int)ranked["grade"]!);
                Assert.Equal(0, (long)Assert.Single(ranked["updateItems"]!.AsArray())!["qty"]!);
                mastery = $"AwakenHeroMulti?heroGroupID={group}&targetAwakeLv=1&heroMapISN=0&artefactISN={scrolls["isn"]}&cKey=proxima-mastery";
                mastered = await Send(client, token, key, mastery);
                Assert.Equal(1, (int)mastered["aLv"]!);
                Assert.Equal(scrollBalance, (long)mastered["aQty"]!);
            }

            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(leveled, await Send(client, token, key, level)));
                Assert.True(JsonNode.DeepEquals(composed, await Send(client, token, key, compose)));
                Assert.True(JsonNode.DeepEquals(ranked, await Send(client, token, key, rank)));
                Assert.True(JsonNode.DeepEquals(mastered, await Send(client, token, key, mastery)));
                var login = await Send(client, token, key, "Login?");
                var hero = Assert.Single(login["heroList"]!.AsArray(), row => (int?)row?["gid"] == group)!;
                Assert.Equal(rankedHeroId, (int)hero["id"]!);
                Assert.Equal(21, (int)hero["lv"]!);
                Assert.Equal(20_136, (long)hero["exp"]!);
                Assert.Equal(1, (int)hero["aLv"]!);
                Assert.True(JsonNode.DeepEquals(leveled["hero"]![0]!["equipments"], hero["equipments"]));
                var inventory = login["inventory"]!.AsArray();
                Assert.Equal(10, (long)Assert.Single(inventory, item => (int?)item?["id"] == fragment)!["qty"]!);
                Assert.DoesNotContain(inventory, item => (int?)item?["id"] == advancedAntimatter);
                Assert.Equal(scrollBalance, inventory.Where(item => (int?)item?["id"] == scroll)
                    .Sum(item => (long)item!["qty"]!));

                var admin = server.Services.GetRequiredService<AccountAdministration>();
                await admin.SelectAsync(await admin.CreateAsync("Second Proxima test account"));
                var otherSession = await admin.OpenSelectedGameSessionAsync();
                var other = await Send(client, otherSession.Binding.Token, otherSession.PacketKey, "Login?");
                Assert.DoesNotContain(other["heroList"]!.AsArray(), hero => (int?)hero?["gid"] == group);
                Assert.DoesNotContain(other["inventory"]!.AsArray(), item => (int?)item?["id"] == fragment);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static string Encode(string text) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(text)));
    }

    [Fact]
    public async Task WorldBossLegendAwardsCurrentSearchPointsToEligibleAssistAndSendsFirstClearBoxOnce()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory, draw: upper => upper - 1);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var growth = server.Services.GetRequiredService<HigherGrowthContent>();
            var gear = server.Services.GetRequiredService<EquipmentContent>();
            var form = growth.Heroes.Values.First(hero => hero.Group == 3 && hero.Tier == 2 && hero.Grade == 6 && hero.Uniform == 0);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "world-boss-assist-test",
                (account, _) =>
                {
                    var original = account.Characters.Single(hero => (int?)JsonNode.Parse(hero.DetailsJson)?["gid"] == form.Group);
                    var state = JsonNode.Parse(original.DetailsJson)!.AsObject();
                    state["grade"] = 6;
                    state["aLv"] = 6;
                    state["pg"] = 0;
                    state["psp"] = 0;
                    state["equipments"] = new JsonArray(Enumerable.Range(1, 4).Select(slot =>
                    {
                        var rankTwenty = gear.Equipment.First(row => row.Value.Group == form.Group && row.Value.Slot == slot && row.Value.Rank == 20);
                        return (JsonNode)new JsonObject { ["id"] = rankTwenty.Key, ["type"] = slot };
                    }).ToArray());
                    account.Characters.Remove(original);
                    account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id,
                        Level = 60, Experience = original.Experience, DetailsJson = state.ToJsonString() });
                    return new GameMasterMutation<bool>(true, "");
                });
            static string Groups(string text) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(text)));
            var first = await Send(client, token, key,
                $"StartWorldBossRaid?rID=1104010&rType=4&heroes={Groups("1,0,0")}&helper={Groups("3,0,0,0,0")}&cKey=wb-psp");
            var finish = $"FinishWorldBossRaid?gameKey={first["gameKey"]}&finishType=1&clearTime=39&cKey=wb-psp-finish";
            var outcome = await Send(client, token, key, finish);
            var potential = Assert.Single(outcome["potentialList"]!.AsArray(), row => (int?)row?["gid"] == 3);
            Assert.Equal(growth.Potentials[$"{form.Group}:1"].SearchPoints, (int)potential!["psp"]!);
            var firstReward = Assert.Single(outcome["rewardList"]!["fcReward"]!["attachedItemList"]!.AsArray());
            Assert.Equal(1960, (int)firstReward!["value"]!);
            Assert.Equal(2, (int)outcome["rewardList"]!["fcReward"]!["isSendMail"]!);
            Assert.True(JsonNode.DeepEquals(outcome, await Send(client, token, key, finish)));
            var mailbox = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
            Assert.Single(mailbox, row => (int?)row?["aID"] == 1960 && (int?)row?["aType"] == 300);
            var account = (await Send(client, token, key, "Login?"))["heroList"]!.AsArray();
            Assert.Equal(growth.Potentials[$"{form.Group}:1"].SearchPoints,
                (int)Assert.Single(account, row => (int?)row?["gid"] == form.Group)!["psp"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task WorldBossChallengeClearsProgressUnlockMissionWithoutConsumingDailyRewards()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var content = server.Services.GetRequiredService<WorldBossContent>();
            var target = content.Stages[1104010];
            var requirements = content.Missions[target.Requirement].ToArray();
            Assert.All(requirements, item => Assert.Contains(item.Condition, new[] { 87, 88, 89 }));
            var requiredRaid = Assert.Single(requirements.Select(item => item.Value).Distinct());
            var helperGroups = requirements.Where(item => item.Condition == 89).Select(item => item.Argument).Distinct();
            static string Groups(string text) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(text)));
            var heroes = Groups("3,0,0");
            var helpers = Groups(string.Join(',', helperGroups));

            for (var i = 1; i <= requirements.Max(item => item.Target); i++)
            {
                var start = await Send(client, token, key,
                    $"StartWorldBossRaid?rID={requiredRaid}&rType=4&heroes={heroes}&helper={helpers}&challengeMode=1&cKey=wb-challenge-{i}");
                var health = i == 1 ? 99 : 100;
                var outcome = await Send(client, token, key,
                    $"FinishWorldBossRaid?gameKey={start["gameKey"]}&finishType=1&clearTime=30&totalRemainHP={health}&cKey=wb-challenge-win-{i}");
                Assert.Equal(0, (int)outcome["playRaidCnt"]!);
                Assert.Equal(0, (int)Raid(outcome, target.RaidId)["isActive"]!);
                if (i == 1)
                {
                    var achievements = (await Send(client, token, key, "GetAchievementList?"))["achievement"]!.AsArray();
                    Assert.DoesNotContain(achievements, row => (int?)row?["achID"] == 37220);
                }
            }

            var permanent = (await Send(client, token, key, "GetAchievementList?"))["achievement"]!.AsArray();
            Assert.Equal(1, (int)Assert.Single(permanent, row => (int?)row?["achID"] == 37220)!["state"]!);
            Assert.DoesNotContain(permanent, row => (int?)row?["achID"] == 33120);
            var fullHealthClaim = await Send(client, token, key, "GetAchievementReward?achievementID=37220&cKey=wb-full-health");
            Assert.Equal(37220, (int)fullHealthClaim["completeAchievementID"]!);

            const string claim = "CompleteBossRaidAchievement?raidID=1104010&type=0&cKey=wb-missions";
            var first = await Send(client, token, key, claim);
            Assert.Equal(1, (int)Raid(first, target.RaidId)["isActive"]!);
            Assert.Equal(requirements.Length, first["achievement"]!.AsArray().Count);
            Assert.All(first["achievement"]!.AsArray(), row => Assert.Equal(2, (int)row!["state"]!));
            Assert.True(JsonNode.DeepEquals(first, await Send(client, token, key, claim)));
            var again = await Send(client, token, key, claim.Replace("wb-missions", "wb-missions-again"));
            Assert.Empty(again["rList"]!.AsArray());
            var login = await Send(client, token, key, "Login?");
            var complete = login["achievementList"]!["completeList"]!.AsArray();
            Assert.All(requirements, item => Assert.Contains(complete, row => (int?)row == item.Id));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task WorldBossDeckAndBattlePersistAndReplayWithoutChangingCounts()
    {
        var directory = TemporaryDirectory();
        // Event task projections can expire independently of the saved battle receipt.
        var clock = new BattleClock(3) { Now = new DateTimeOffset(2026, 12, 26, 3, 59, 58, TimeSpan.Zero) };
        try
        {
            string token, key, fight, finish;
            JsonObject result;
            int stageId;
            var heroes = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes("3,0,0")));
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var content = server.Services.GetRequiredService<WorldBossContent>();
                var firstStage = content.Stages.Values.First(x => x.Type == 1 && x.Unlock == RaidUnlock.Available);
                stageId = firstStage.StageId;
                var nextStage = content.Stages.Values.Single(x => x.Unlock == RaidUnlock.PreviousRaid && x.Requirement == firstStage.RaidId);
                var info = await Send(client, token, key, "GetBossRaidInfo?");
                Assert.Equal(0, (int)info["playRaidCnt"]!);
                Assert.Equal(0, (int)Raid(info, nextStage.RaidId)["isActive"]!);

                var deckRequest = $"ChangeBossRaidDeck?raidGID={firstStage.Group}&heroGID1=3,0,0&hheroGID1=2,0,0,0,0&dealerIndex=1&teamBuffPreset=2&cKey=wb-deck";
                var deck = await Send(client, token, key, deckRequest);
                Assert.Equal(3, (int)deck["deckList"]!["deckInfo"]![0]!["hSlots"]![0]!);
                Assert.True(JsonNode.DeepEquals(deck, await Send(client, token, key, deckRequest)));

                var ready = await Send(client, token, key, $"EnterBossRaid?rID={firstStage.RaidId}&needTeamRank=1");
                Assert.True(JsonNode.DeepEquals(deck["deckList"], ready["deckList"]));
                Assert.Equal(firstStage.Group, (int)ready["raidGID"]!);
                await Send(client, token, key, $"GetBossRaidPracticeResult?rID={firstStage.RaidId}&heroes={heroes}&remainTime=240000");
                Assert.Equal(0, (int)(await Send(client, token, key, "GetBossRaidInfo?"))["playRaidCnt"]!);

                var abandoned = await Send(client, token, key,
                    $"StartWorldBossRaid?rID={firstStage.RaidId}&rType=1&heroes={heroes}&helper=&cKey=wb-attempt");
                var failure = await Send(client, token, key,
                    $"FinishWorldBossRaid?gameKey={abandoned["gameKey"]}&finishType=0&cKey=wb-loss");
                Assert.Equal(0, (int)failure["playRaidCnt"]!);
                Assert.Equal(0, (int)Raid(failure, firstStage.RaidId)["isClear"]!);

                fight = $"StartWorldBossRaid?rID={firstStage.RaidId}&rType=1&heroes={heroes}&helper=&cKey=wb-main";
                var started = await Send(client, token, key, fight);
                Assert.True(JsonNode.DeepEquals(started, await Send(client, token, key, fight)));
                finish = $"FinishWorldBossRaid?gameKey={started["gameKey"]}&finishType=1&cKey=wb-win";
                result = await Send(client, token, key, finish);
                Assert.Equal(1, (int)result["playRaidCnt"]!);
                Assert.Equal(1, (int)Raid(result, firstStage.RaidId)["isClear"]!);
                Assert.Equal(1, (int)Raid(result, nextStage.RaidId)["isActive"]!);
                Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, finish)));
            }

            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, finish)));
                var login = await Send(client, token, key, "Login?");
                Assert.Contains(login["stagePlayInfo"]!["stageClearInfo"]!.AsArray(),
                    row => (int?)row?["id"] == stageId && (int?)row?["cc"] == 1);
                clock.Now = clock.Now.AddDays(1);
                var refreshed = await Send(client, token, key, "GetBossRaidInfo?");
                Assert.Equal(0, (int)refreshed["playRaidCnt"]!);
                Assert.Empty(refreshed["usedRaidHeroes"]!.AsArray());
                Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, finish)));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task WorldBossFixedFirstClearRewardsAreMailedAndClaimedOnce()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var content = server.Services.GetRequiredService<WorldBossContent>();
            var mailbox = server.Services.GetRequiredService<MailboxService>();
            Assert.All(content.Draws.Keys, mailbox.ValidateRandomPool);
            var requestNo = 0;
            async Task<JsonObject> Win(int raid)
            {
                var started = await Send(client, token, key,
                    $"StartWorldBossRaid?rID={raid}&heroes=MywwLDA%3D&helper=&challengeMode=1&cKey=wb-first-{++requestNo}");
                var finish = $"FinishWorldBossRaid?gameKey={started["gameKey"]}&finishType=1";
                var result = await Send(client, token, key, finish);
                Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, finish)));
                Assert.Equal(1, (int)Raid(result, raid)["fc"]!);
                return result["rewardList"]!["fcReward"]!.AsObject();
            }

            Assert.Contains((await Win(1304001))["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == 8164);
            Assert.Contains((await Win(1304010))["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == 504001301);
            Assert.Contains((await Win(1805050))["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == 32000059);
            Assert.Empty(await Win(1304001));
            Assert.Empty(await Win(1304010));
            Assert.Empty(await Win(1805050));

            var mail = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
            foreach (var item in new[] { 8164, 504001301, 32000059 })
            {
                var row = Assert.Single(mail, row => (int?)row?["aID"] == item)!;
                Assert.Equal(1, (int)row["aQty"]!);
                var claim = await Send(client, token, key,
                    $"AcquireMailItem?mailNo={row["no"]}&chosenType=0&pickItemID=-1&cKey=wb-first-mail-{item}");
                if (item == 32000059)
                    Assert.Equal(item, (int)Assert.Single(claim["attachEmblemList"]!.AsArray())!["emblemID"]!);
            }
            var store = server.Services.GetRequiredService<IGameMasterStore>();
            var inventory = (await store.ReadGameMasterStateAsync(1))!.Items;
            var icon = Assert.Single(inventory, row => row.ItemId == 8164 && row.Quantity == 1);
            Assert.Contains(inventory, row => row.ItemId == 504001301 && row.Quantity == 1 &&
                !string.IsNullOrEmpty((string?)JsonNode.Parse(row.DetailsJson)?["opt"]));
            var used = await Send(client, token, key, $"UseItem?itemType=324&isn={icon.InstanceId}&cKey=wb-first-icon");
            Assert.Equal(8164, (int)used["repIcon"]!);
            var selected = await Send(client, token, key, "SetRepIcon?itemId=8164&cKey=wb-first-icon-select");
            Assert.Equal(8164, (int)selected["repIconId"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task WorldBossDailyRerollLocalScoresAndBookSelectorAreScopedToAccountAndDay()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, draw: count => count - 1, clock: clock);
            using var client = server.CreateClient();
            var (aToken, aKey) = await CreateAccountAsync(server, client);
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            var bId = await admin.CreateAsync("Second World Boss player");
            await admin.SelectAsync(bId);
            var b = await admin.OpenSelectedGameSessionAsync();
            var store = server.Services.GetRequiredService<IGameMasterStore>();
            await store.ExecuteManagementAsync(1, "world-boss-daily-test", (account, _) =>
            {
                var saved = account.Progress.Single(row => row.Name == "stagePlayInfo");
                var clear = JsonNode.Parse(saved.ValueJson)!;
                clear["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 3311001, ["cc"] = 1, ["br"] = 3 });
                saved.ValueJson = clear.ToJsonString();
                account.Balances.Single(balance => balance.Resource == "gcoin").Amount = 5_000_000;
                account.Progress.Add(new AccountProgress { Name = WorldBossService.Progress, ValueJson = """{"bonusCount":9}""" });
                return new GameMasterMutation<bool>(true, "");
            });

            var initial = await Send(client, aToken, aKey, "GetBossRaidInfo?");
            var initialDaily = (int)initial["raidInfo"]!["dailyLegend"]!;
            var reroll = await Send(client, aToken, aKey, "ChangeDailyBossRaid?dailyType=2&tg=&cKey=wb-reroll");
            var group = (int)reroll["dstRID"]!;
            Assert.NotEqual(initialDaily, group);
            Assert.Equal(group, (int)Assert.Single(reroll["history"]!.AsArray())!);
            Assert.Equal(4_900_000, (long)reroll["ugi"]!["gcoin"]!);
            Assert.True(JsonNode.DeepEquals(reroll, await Send(client, aToken, aKey, "ChangeDailyBossRaid?dailyType=2&tg=&cKey=wb-reroll")));
            var content = server.Services.GetRequiredService<WorldBossContent>();
            var raid = content.Stages.Values.Single(stage => content.IsLegend(stage) && stage.Group == group && stage.Difficulty == 1);
            var nextMaster = content.MasterLevels[group].First();
            await store.ExecuteManagementAsync(1, "world-boss-conquest-level-test", (account, _) =>
            {
                var saved = account.Progress.Single(row => row.Name == WorldBossService.Progress);
                var progress = JsonNode.Parse(saved.ValueJson)!.AsObject();
                progress["masters"] = new JsonObject
                {
                    [group.ToString(System.Globalization.CultureInfo.InvariantCulture)] = new JsonObject
                    {
                        ["points"] = nextMaster.Points - 1,
                    },
                };
                saved.ValueJson = progress.ToJsonString();
                return new GameMasterMutation<bool>(true, "");
            });
            var localRank = $"ViewWorldBossRaidRank?rGID={group}&pg=0";
            var practice = await Send(client, aToken, aKey, $"GetBossRaidPracticeResult?rID={raid.RaidId}&remainTime=260000");
            Assert.Equal(760_000, (int)practice["cSco"]!);
            Assert.Empty((await Send(client, aToken, aKey, localRank))["raidRank"]!.AsArray());

            async Task<JsonObject> Win(string token, string key, int remaining)
            {
                var started = await Send(client, token, key,
                    $"StartWorldBossRaid?rID={raid.RaidId}&heroes=MywwLDA%3D&helper=&cKey=wb-scored-fight");
                return await Send(client, token, key,
                    $"FinishWorldBossRaid?gameKey={started["gameKey"]}&finishType=1&remainTime={remaining}");
            }

            var victory = await Win(aToken, aKey, 200_000);
            Assert.Equal(content.BonusLimit, (int)victory["raidInfo"]!["bonusCount"]!);
            Assert.Equal(700_000, (int)victory["cSco"]!);
            Assert.Equal(300, (int)victory["raidLevel"]!["exp"]!);
            var ranks = victory["raidInfo"]!["rankInfo"]!.AsArray();
            var mastery = Assert.Single(ranks, row => (int?)row?["raidGroupID"] == group)!;
            Assert.Equal(nextMaster.Points + 199, (long)mastery["mstExp"]!);
            Assert.Equal(nextMaster.Level, (int)mastery["mstLv"]!);
            var masteryReward = Assert.Single(victory["rewardList"]!["mlReward"]!["attachedItemList"]!.AsArray())!;
            Assert.Equal(nextMaster.Reward!.Value, (int)masteryReward["value"]!);
            Assert.Equal(nextMaster.Reward!.Quantity, (int)masteryReward["qty"]!);
            var daily = victory["rewardList"]!["dReward"]!["attachedItemList"]!.AsArray();
            Assert.Equal(31, (int)Assert.Single(daily, row => (int?)row?["value"] == 1330001)!["qty"]!);
            var normal = victory["rewardList"]!["cReward"]!["attachedItemList"]!.AsArray();
            Assert.InRange((int)Assert.Single(normal, row => (int?)row?["value"] == 1140002)!["qty"]!, 28, 31);
            var box = (int)Assert.Single(normal, row => (int?)row?["value"] is >= 13909 and <= 13914)!["value"]!;
            var boxMail = Assert.Single((await Send(client, aToken, aKey, "GetMailList?"))["mailList"]!.AsArray(),
                row => (int?)row?["aID"] == box)!;
            var opened = await Send(client, aToken, aKey,
                $"AcquireMailItem?mailNo={boxMail["no"]}&chosenType=2&pickItemID=-1&cKey=wb-jarvis-open");
            var chip = (int)opened["sendMailItem"]!["value"]!;
            Assert.Contains(content.Draws[box], row => row.Value == chip);
            var chipMail = Assert.Single((await Send(client, aToken, aKey, "GetMailList?"))["mailList"]!.AsArray(),
                row => (int?)row?["aID"] == chip)!;
            var receive = $"AcquireMailItem?mailNo={chipMail["no"]}&chosenType=0&pickItemID=-1&cKey=wb-jarvis-claim";
            var collected = await Send(client, aToken, aKey, receive);
            var attachment = Assert.Single(collected["attachTeamBuffList"]!.AsArray())!;
            Assert.Equal(chip, (int)attachment["id"]!);
            Assert.NotEmpty((string)attachment["optionData"]!);
            Assert.True(JsonNode.DeepEquals(collected, await Send(client, aToken, aKey, receive)));
            var mailbox = server.Services.GetRequiredService<MailboxService>();
            var prior = (await store.ReadGameMasterStateAsync(1))!.Items.GroupBy(row => row.ItemId)
                .ToDictionary(rows => rows.Key, rows => rows.Sum(row => row.Quantity));
            var duplicate = await store.ExecuteManagementAsync(1, "world-boss-chip-duplicate-test", (account, now) =>
                new GameMasterMutation<long>(mailbox.QueueNormal(account, 35, now, int.MaxValue, new(100, chip, 1)), ""));
            var duplicateClaim = await Send(client, aToken, aKey,
                $"AcquireMailItem?mailNo={duplicate}&chosenType=0&pickItemID=-1&cKey=wb-jarvis-duplicate");
            Assert.Empty(duplicateClaim["attachTeamBuffList"]!.AsArray());
            var conversion = Assert.Single(duplicateClaim["convertTeamBuffList"]!.AsArray())!;
            Assert.Equal(chip, (int)conversion["originTeamBuffID"]!);
            var material = (int)conversion["replacedItemID"]!;
            var increase = (int)conversion["replaceQty"]!;
            Assert.Contains(duplicateClaim["updateItemList"]!.AsArray(),
                row => (int?)row?["id"] == material);
            Assert.Equal(prior.GetValueOrDefault(material) + increase,
                (await store.ReadGameMasterStateAsync(1))!.Items.Where(row => row.ItemId == material).Sum(row => row.Quantity));
            var profile = await Send(client, aToken, aKey, "Login?");
            Assert.Equal(chip, (int)Assert.Single(profile["userTeamBuffInfo"]!["teamBuffItemList"]!.AsArray())!["id"]!);

            await Win(b.Binding.Token, b.PacketKey, 230_000);
            var standings = await Send(client, aToken, aKey, localRank);
            Assert.Equal(new[] { bId, 1L }, standings["raidRank"]!.AsArray().Select(row => (long)row!["uID"]!));
            Assert.Equal(2, (int)standings["myRank"]!["rank"]!);
            Assert.NotEmpty((string)standings["myRank"]!["hIDs"]!);
            Assert.Empty((await Send(client, aToken, aKey,
                $"ViewWorldBossRaidRank?rGID={group}&pg=1"))["raidRank"]!.AsArray());

            var claimed = await Send(client, aToken, aKey, "GetWorldBossBonusReward?cKey=wb-book");
            Assert.Equal(0, (int)claimed["bonusCount"]!);
            Assert.Equal(content.BonusSelector, (int)Assert.Single(claimed["attachedItemList"]!.AsArray())!["value"]!);
            Assert.True(JsonNode.DeepEquals(claimed, await Send(client, aToken, aKey, "GetWorldBossBonusReward?cKey=wb-book")));
            var otherBook = await Send(client, b.Binding.Token, b.PacketKey, "GetWorldBossBonusReward?cKey=wb-book");
            Assert.Empty(otherBook["attachedItemList"]!.AsArray());
            var mail = (await Send(client, aToken, aKey, "GetMailList?"))["mailList"]!.AsArray();
            var selector = Assert.Single(mail, row => (int?)row?["aID"] == content.BonusSelector)!;
            await Send(client, aToken, aKey,
                $"AcquireMailItem?mailNo={selector["no"]}&chosenType=1&pickItemID=1130003&cKey=wb-book-select");

            await admin.ResetAsync(bId);
            var afterReset = await Send(client, aToken, aKey, localRank);
            Assert.Equal(1L, (long)Assert.Single(afterReset["raidRank"]!.AsArray())!["uID"]!);

            var target = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(
                initialDaily.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            var autoRequest = $"ChangeDailyBossRaid?dailyType=2&tg={target}&cKey=wb-auto-reroll";
            var auto = await Send(client, aToken, aKey, autoRequest);
            var history = auto["history"]!.AsArray().Select(row => (int)row!).ToArray();
            Assert.InRange(history.Length, 1, content.Daily.MaximumAttempts);
            var previous = group;
            foreach (var current in history) { Assert.NotEqual(previous, current); previous = current; }
            Assert.Equal(history.Length + 1, (int)auto["drcnt"]!);
            Assert.Equal(4_900_000L - Enumerable.Range(1, history.Length)
                .Sum(i => content.Daily.InitialCost + (long)i * content.Daily.CostIncrement), (long)auto["ugi"]!["gcoin"]!);
            Assert.DoesNotContain(initialDaily, history.SkipLast(1));
            if (history.Length < content.Daily.MaximumAttempts) Assert.Equal(initialDaily, history[^1]);
            Assert.True(JsonNode.DeepEquals(auto, await Send(client, aToken, aKey, autoRequest)));

            clock.Now = clock.Now.AddDays(1);
            var refreshed = await Send(client, aToken, aKey, "GetBossRaidInfo?");
            Assert.Equal(0, (int)refreshed["drcnt"]!);
            Assert.Equal(0, (int)refreshed["playRaidCnt"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static JsonObject Raid(JsonObject result, int id) =>
        result["raidInfo"]!["raidList"]!.AsArray().OfType<JsonObject>().Single(row => (int?)row["rID"] == id);

    [Fact]
    public async Task WorldBossUsesCurrentRewardsAndScaledExperienceInTheSixNormalModes()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            var awardRare = false;
            await using var server = new WarServer(directory, draw: count => awardRare && (count is 20 or 100) ? 0 : count - 1, clock: clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var content = server.Services.GetRequiredService<WorldBossContent>();
            var stores = server.Services.GetRequiredService<IGameMasterStore>();
            var cases = new[] { (100000, 2, 67), (101000, 5, 135), (102001, 7, 225),
                (1104001, 10, 300), (1705001, 12, 375), (2106001, 15, 450) };
            await stores.ExecuteManagementAsync(1, "world-boss-mode-test-unlocks", (account, _) =>
            {
                var saved = account.Progress.Single(row => row.Name == "stagePlayInfo");
                var progress = JsonNode.Parse(saved.ValueJson)!;
                foreach (var (raid, _, _) in cases.Skip(1))
                    progress["stageClearInfo"]!.AsArray().Add(new JsonObject
                        { ["id"] = content.Stages[raid].StageId, ["cc"] = 1, ["br"] = 3 });
                saved.ValueJson = progress.ToJsonString();
                return new GameMasterMutation<bool>(true, "");
            });

            var info = await Send(client, token, key, "GetBossRaidInfo?");
            Assert.Equal(1, (int)Raid(info, 100000)["isOpen"]!);
            Assert.Equal(0, (int)Raid(info, 200000)["isOpen"]!);
            var experience = 0;
            foreach (var (raid, tickets, points) in cases)
            {
                var stage = content.Stages[raid];
                var start = await Send(client, token, key,
                    $"StartWorldBossRaid?rID={raid}&heroes=MywwLDA%3D&helper=&cKey=wb-mode-{stage.Type}");
                Assert.Equal(stage.Type >= 2 ? 5 : 0, (int)start["maxContinueCnt"]!);
                var wire = $"FinishWorldBossRaid?gameKey={start["gameKey"]}&finishType=1&remainTime=250000";
                var finish = await Send(client, token, key, wire);
                Assert.True(JsonNode.DeepEquals(finish, await Send(client, token, key, wire)));
                var conquest = (stage.Difficulty + 4) * 100_000 + 250_000;
                Assert.Equal(conquest, (int)finish["cSco"]!);
                var rank = await Send(client, token, key, $"ViewWorldBossRaidRank?rGID={stage.Group}&pg=0");
                Assert.Equal(conquest + (int)finish["gSco"]!, (int)rank["myRank"]!["score"]!);
                var ordinary = finish["rewardList"]!["cReward"]!["attachedItemList"]!.AsArray();
                Assert.Equal(tickets, (int)Assert.Single(ordinary, row => (int?)row?["value"] == 2001)!["qty"]!);
                foreach (var row in content.Rewards[(stage.RewardGroup, 0)].Distinct().Where(row => content.HeroFragments.Contains(row.Value)))
                    Assert.Equal(5, (int)Assert.Single(ordinary, reward => (int?)reward?["value"] == row.Value)!["qty"]!);
                if (stage.Type == 6)
                {
                    Assert.Equal(1, (int)Assert.Single(ordinary, row => (int?)row?["value"] == 9932)!["qty"]!);
                    Assert.Contains(ordinary, row => (int?)row?["value"] == 13915);
                }
                Assert.Equal(experience += points, (int)finish["raidLevel"]!["exp"]!);
                clock.Now = clock.Now.AddDays(1);
            }
            var next = await Send(client, token, key, "GetBossRaidInfo?");
            Assert.Equal(1, (int)Raid(next, 100000)["isClear"]!);
            Assert.Equal(0, (int)Raid(next, 100000)["isOpen"]!);
            Assert.Equal(1, (int)Raid(next, 200000)["isOpen"]!);

            awardRare = true;
            var rareStart = await Send(client, token, key,
                "StartWorldBossRaid?rID=200000&heroes=MywwLDA%3D&helper=&cKey=wb-beginner-rare");
            var rareFinish = await Send(client, token, key, $"FinishWorldBossRaid?gameKey={rareStart["gameKey"]}&finishType=1");
            var rare = Assert.Single(rareFinish["rewardList"]!["cReward"]!["attachedItemList"]!.AsArray(),
                reward => (int?)reward?["type"] == 300);
            Assert.Equal(1599, (int)rare!["value"]!);
            Assert.Equal(1, (int)rare["qty"]!);
            Assert.Equal(1, (int)Assert.Single(rareFinish["collectionReward"]!.AsArray())!["qty"]!);
            Assert.Equal(1, (int)Raid(rareFinish, 500000)["isOpen"]!);
            Assert.Single((await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray(),
                row => (int?)row?["aID"] == 1599 && (int?)row?["aType"] == 300);

            awardRare = false;
            JsonObject? masteryGrant = null;
            // The earlier fixture prepared entry only. Earn every subsequent mastery point in a real settlement.
            for (var attempt = 0; attempt < 7 && masteryGrant is null; attempt++)
            {
                clock.Now = clock.Now.AddDays(1);
                var started = await Send(client, token, key,
                    $"StartWorldBossRaid?rID=2106001&heroes=MywwLDA%3D&cKey=wb-mythic-conquest-{attempt}");
                var finishWire = $"FinishWorldBossRaid?gameKey={started["gameKey"]}&finishType=1&remainTime=250000";
                var finished = await Send(client, token, key, finishWire);
                if (finished["rewardList"]?["mlReward"]?["attachedItemList"] is not JsonArray rewards ||
                    rewards.SingleOrDefault(row => (int?)row?["value"] == 1330003) is not JsonObject reward) continue;
                masteryGrant = reward;
                Assert.True(JsonNode.DeepEquals(finished, await Send(client, token, key, finishWire)));
            }
            Assert.NotNull(masteryGrant);
            Assert.Equal(50, (int)masteryGrant["qty"]!);
            var after = await Send(client, token, key, "Login?");
            Assert.Equal(50, (int)Assert.Single(after["inventory"]!.AsArray(), row => (int?)row?["id"] == 1330003)!["qty"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task WorldBossContinueChargesOnceAcrossRestartAndGrowthOnlyReplacesLowerRankRecords()
    {
        var directory = TemporaryDirectory();
        const int raid = 1104001;
        const string continueWire = "ContinueBossRaid?raidID=1104001&cKey=wb-paid-first";
        const string rank = "ViewWorldBossRaidRank?rGID=1011&pg=0";
        var clock = new BattleClock(3);
        try
        {
            string token, key, gameKey, team;
            JsonObject continued;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var content = server.Services.GetRequiredService<HigherGrowthContent>();
                var form = content.Heroes.Values.First(hero => hero.Group == 3 && hero.Tier == 2 && hero.Grade == 6 && hero.Uniform == 0);
                var store = server.Services.GetRequiredService<IGameMasterStore>();
                await store.ExecuteManagementAsync(1, "world-boss-paid-and-rank-test", (account, _) =>
                {
                    var prior = account.Characters.Single(hero => (int?)JsonNode.Parse(hero.DetailsJson)?["gid"] == form.Group);
                    var state = JsonNode.Parse(prior.DetailsJson)!.AsObject();
                    state["grade"] = 6;
                    account.Characters.Remove(prior);
                    account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id, Level = prior.Level,
                        Experience = prior.Experience, DetailsJson = state.ToJsonString() });
                    account.Balances.Single(balance => balance.Resource == "gcashFree").Amount = 900;
                    account.Balances.Single(balance => balance.Resource == "gcashPay").Amount = 3100;
                    account.Progress.Add(new AccountProgress { Name = WorldBossService.Progress,
                        ValueJson = """{"masters":{"1011":{"best":900000}}}""" });
                    return new GameMasterMutation<bool>(true, "");
                });

                team = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes("3,3,99999")));
                var start = await Send(client, token, key,
                    $"StartWorldBossRaid?rID={raid}&heroes={team}&helper=&cKey=wb-paid-start");
                gameKey = (string)start["gameKey"]!;
                Assert.Equal(1, (int)start["isEnableContinue"]!);
                Assert.Equal(600, (int)start["nextContinuePrice"]!);
                Assert.Equal(5, (int)start["maxContinueCnt"]!);
                continued = await Send(client, token, key, continueWire);
                Assert.Equal(4, (int)continued["maxContinueCnt"]!);
                Assert.Equal(3400, (int)continued["remainCash"]!);
            }
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(continued, await Send(client, token, key, continueWire)));
                for (var payment = 2; payment <= 5; payment++)
                {
                    var applied = await Send(client, token, key, $"ContinueBossRaid?raidID={raid}&cKey=wb-paid-{payment}");
                    Assert.Equal(5 - payment, (int)applied["maxContinueCnt"]!);
                    Assert.Equal(4000 - 600 * payment, (int)applied["remainCash"]!);
                    Assert.Equal(payment < 5 ? 600 : 0, (int)applied["nextContinuePrice"]!);
                }
                Assert.True(JsonNode.DeepEquals(continued, await Send(client, token, key, continueWire)));
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var accountId = await admin.CreateAsync("Second World Boss continue profile");
                await admin.SelectAsync(accountId);
                var other = await admin.OpenSelectedGameSessionAsync();
                var store = server.Services.GetRequiredService<IGameMasterStore>();
                await store.ExecuteManagementAsync(accountId, "world-boss-paid-other-profile", (account, _) =>
                {
                    account.Balances.Single(balance => balance.Resource == "gcashFree").Amount = 600;
                    account.Balances.Single(balance => balance.Resource == "gcashPay").Amount = 0;
                    return new GameMasterMutation<bool>(true, "");
                });
                var otherStart = await Send(client, other.Binding.Token, other.PacketKey,
                    $"StartWorldBossRaid?rID={raid}&heroes={team}&helper=&cKey=wb-paid-start");
                Assert.Equal(5, (int)otherStart["maxContinueCnt"]!);
                var otherContinue = await Send(client, other.Binding.Token, other.PacketKey, continueWire);
                Assert.Equal(4, (int)otherContinue["maxContinueCnt"]!);
                Assert.Equal(0, (int)otherContinue["remainCash"]!);
                var wallet = (await store.ReadGameMasterStateAsync(1))!.Balances;
                Assert.Equal(1000, wallet["gcashFree"] + wallet["gcashPay"]);
                var practice = await Send(client, token, key, $"GetBossRaidPracticeResult?rID={raid}&heroes={team}&remainTime=299999");
                Assert.Equal(123198, (int)practice["gSco"]!);
                Assert.Equal(900000, (int)(await Send(client, token, key, rank))["myRank"]!["score"]!);

                var firstWire = $"FinishWorldBossRaid?gameKey={gameKey}&finishType=1&remainTime=200000";
                var first = await Send(client, token, key, firstWire);
                Assert.Equal(123198, (int)first["gSco"]!);
                Assert.Equal(700000, (int)first["cSco"]!);
                Assert.Equal(900000, (int)(await Send(client, token, key, rank))["myRank"]!["score"]!);
                var later = await Send(client, token, key,
                    $"StartWorldBossRaid?rID={raid}&heroes={team}&helper=&challengeMode=1&cKey=wb-challenge-score");
                Assert.Equal(0, (int)later["isEnableContinue"]!);
                await Send(client, token, key, $"FinishWorldBossRaid?gameKey={later["gameKey"]}&finishType=1&remainTime=299999");
                Assert.Equal(923197, (int)(await Send(client, token, key, rank))["myRank"]!["score"]!);
                Assert.True(JsonNode.DeepEquals(first, await Send(client, token, key, firstWire)));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
