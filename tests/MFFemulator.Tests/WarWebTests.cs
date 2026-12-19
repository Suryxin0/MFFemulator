using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed class WarWebTests
{
    [Fact]
    public async Task TeamPositionsDeckUnlocksAndStrikerSurviveRestartAndReplay()
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key;
            const long representative = 1061000126;
            const string unlock = "UnlockDeck?cKey=team-4";
            const string equip = "EquipStrikerSlot?targetHeroGroupID=3&strikerHeroGroupID=1&equipType=1&cKey=striker-first";
            JsonObject first;
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "team-test-wallet", (account, _) =>
                {
                    account.Balances.Single(balance => balance.Resource == "gcashFree").Amount = 500;
                    return new GameMasterMutation<bool>(true, "");
                });
                first = await Send(client, token, key, unlock);
                Assert.Equal(1, (int)first["numDecksPurchased"]!);
                Assert.Equal(400, (long)first["ugi"]!["gcashFree"]!);
                var second = await Send(client, token, key, "UnlockDeck?cKey=team-5");
                Assert.Equal(2, (int)second["numDecksPurchased"]!);
                Assert.Equal(200, (long)second["ugi"]!["gcashFree"]!);
                var deck = await Send(client, token, key,
                    "ChangeDeck?heroID=0,0,0,0,0,0,0,0,0,0,0,0,1091000326,1061000126,1041000726&curDeck=5&startIdx=0,0,0,0,1&cKey=team-five");
                Assert.Equal(5, (int)deck["curDeck"]!);
                var striker = await Send(client, token, key, equip);
                Assert.Equal(1, (int)striker["hero"]![0]!["strikerSlot"]!);
                await Send(client, token, key, "EquipStrikerSlot?targetHeroGroupID=3&strikerHeroGroupID=7&equipType=1&cKey=striker-replace");
                var represented = await Send(client, token, key, $"SetRepHero?hi={representative}&cKey=representative");
                Assert.Equal(representative, (long)represented["repHeroId"]!);
                Assert.IsType<JsonArray>((await Send(client, token, key, "EnhancedHeroScoreList?"))["scoreList"]);
            }
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(first, await Send(client, token, key, unlock)));
                await Send(client, token, key, equip);
                var login = await Send(client, token, key, "Login?");
                var profile = login["accountInfo"]!;
                Assert.Equal(2, (int)profile["numDecksPurchased"]!);
                Assert.Equal(5, (int)profile["curDeckNo"]!);
                Assert.Equal(1, (int)profile["startIdx"]![4]!);
                Assert.Equal(representative, (long)profile["repHeroId"]!);
                Assert.Equal(200, (long)profile["cash"]!);
                Assert.Equal(7, (int)login["heroList"]!.AsArray().Single(hero => (int?)hero?["gid"] == 3)!["strikerSlot"]!);
                var removed = await Send(client, token, key,
                    "EquipStrikerSlot?targetHeroGroupID=3&strikerHeroGroupID=7&equipType=2&cKey=striker-remove");
                Assert.Equal(0, (int)removed["hero"]![0]!["strikerSlot"]!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task DimensionSweepAndContributionAdvanceEpicQuestExactlyOnce()
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key;
            JsonObject claimed;
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var quest = await Send(client, token, key, "StartEpicQuest?eqgi=0&cKey=epic-start");
                Assert.Equal(28, (int)quest["eqHero"]!["gid"]!);
                Assert.Equal(4000001, (int)Quest(quest)["eqi"]!);
                await Send(client, token, key, "StartEpicQuest?eqgi=2&cKey=energy-epic-start");

                var fail = await Play(client, token, key, 450101, "fail", finished: false);
                Assert.Equal(450101, (int)fail["stageID"]!);
                Assert.Equal(0, (int)fail["farmingMaxClearDifficulty"]!);
                var clear = await Play(client, token, key, 450101, "clear");
                Assert.Equal(1, (int)clear["addFMScore"]!);
                Assert.Equal(1, (int)clear["farmingMaxClearDifficulty"]!);
                Assert.Equal("1", (string?)Quest(clear)["eqv"]);
                var login = await Send(client, token, key, "Login?");
                Assert.Equal(1, (int)login["farmingMaxClearDifficulty"]!);
                var ticket = Assert.Single(login["inventory"]!.AsArray(), row => (int?)row?["id"] == 2001);
                var before = (long)ticket!["qty"]!;
                // The next rotation uses a different map ID at the same difficulty.
                var sweepRequest = $"UseItem?isn={ticket["isn"]}&itemType=301&stageID=450201&ticketCount=4&hiddenTicketISN=0&cKey=sweep";
                var sweep = await Send(client, token, key, sweepRequest);
                Assert.Equal(before - 4, (long)sweep["qty"]!);
                Assert.Equal(4, sweep["clearTicketRewardList"]!.AsArray().Count);
                Assert.Equal(5, (int)sweep["fInfo"]!["accScore"]!);
                Assert.Equal(1, (int)Quest(sweep)["isComplete"]!);
                Assert.True(JsonNode.DeepEquals(sweep, await Send(client, token, key, sweepRequest)));

                var contribution = await Send(client, token, key, "GetFarmingMissionReward?rewardAll=1&cKey=dim-claim");
                Assert.Equal(1, (int)contribution["fInfo"]!["dailyRewardCount"]!);
                Assert.Equal(3_000_000, (int)contribution["attachedItemList"]![0]!["qty"]!);
                var change = "ChangeFarmingRewardHero?cKey=hero-change";
                var reroll = await Send(client, token, key, change);
                Assert.Equal(1, (int)reroll["fInfo"]!["changeHeroCnt"]!);
                Assert.Equal(2_985_000, (int)reroll["coin"]!);
                Assert.True(JsonNode.DeepEquals(reroll, await Send(client, token, key, change)));
                claimed = await Send(client, token, key, "ClaimEpicQuestRewards?eqgi=0&cKey=epic-claim");
                Assert.Equal(10, (int)claimed["eqHero"]!["lv"]!);
                Assert.Equal(4000002, (int)Quest(claimed)["eqi"]!);
                var energyQuest = await Send(client, token, key, "ClaimEpicQuestRewards?eqgi=2&cKey=energy-epic-claim");
                Assert.Equal(4200002, (int)energyQuest["eqInfo"]!["eqList"]![1]!["eqi"]!);
                const string spendRequest = "StartStages?stageID=450101&useEnergy=1&cKey=energy-quest-battle";
                var spend = await Send(client, token, key, spendRequest);
                Assert.Equal("6", (string?)spend["eqInfo"]!["eqList"]![1]!["eqv"]);
                Assert.True(JsonNode.DeepEquals(spend, await Send(client, token, key, spendRequest)));
                var nextSweep = await Send(client, token, key, sweepRequest.Replace("ticketCount=4", "ticketCount=10")
                    .Replace("cKey=sweep", "cKey=next-sweep"));
                Assert.Equal("25", (string?)nextSweep["eqInfo"]!["eqList"]![1]!["eqv"]);
                var nextReward = await Send(client, token, key, "GetFarmingMissionReward?rewardAll=1&cKey=dim-claim-more");
                Assert.Equal(3, (int)nextReward["fInfo"]!["dailyRewardCount"]!);
                Assert.Contains(nextReward["attachedItemList"]!.AsArray(), row => (int?)row?["type"] == 300);
                Assert.Equal(3, (int)nextReward["isSendMail"]!);
                var box = Assert.Single(nextReward["attachedItemList"]!.AsArray(), row => (int?)row?["type"] == 300);
                Assert.Single((await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray(),
                    row => (int?)row?["aID"] == (int)box!["value"]!);
                Assert.Equal(1, (int)Quest(nextReward)["isComplete"]!);
            }
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(claimed,
                    await Send(client, token, key, "ClaimEpicQuestRewards?eqgi=0&cKey=epic-claim")));
                var login = await Send(client, token, key, "Login?");
                Assert.Equal(1, (int)FindClear(login, 450101)["cc"]!);
                Assert.Equal(14, (int)FindClear(login, 450201)["cc"]!);
                Assert.Equal(1, (int)login["farmingMaxClearDifficulty"]!);
                Assert.Equal(3, (int)login["fInfo"]!["dailyRewardCount"]!);
                Assert.Equal(4000002, (int)Quest(login)["eqi"]!);
                Assert.Equal("1", (string?)Quest(login)["eqv"]);
                Assert.Equal("25", (string?)login["eqInfo"]!["eqList"]![1]!["eqv"]);
                Assert.Equal(10, (int)login["heroList"]!.AsArray().Single(row => (int?)row?["gid"] == 28)!["lv"]!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task FullCampaignCanProgressAlongAllPrerequisitesWithoutStagingAnyClears()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "test-energy", (account, _) =>
            {
                account.Balances.Single(balance => balance.Resource == "ge").Amount = 600;
                return new GameMasterMutation<bool>(true, "");
            });
            var remaining = server.Services.GetRequiredService<StoryContent>().Stages.ToDictionary(stage => stage.StageId);
            var completed = new HashSet<int>();
            while (remaining.Count > 0)
            {
                var stage = remaining.Values.First(row => row.RequiredClearStages!.All(completed.Contains));
                var started = await Send(client, token, key,
                    $"StartStory?stageID={stage.StageId}&heroes=MywxLDc=&cKey=story-{stage.StageId}");
                await Send(client, token, key,
                    $"FinishStory?stageID={stage.StageId}&gameKey={started["gameKey"]}&finished=1&aliveCnt=3");
                completed.Add(stage.StageId);
                remaining.Remove(stage.StageId);
            }
            var login = await Send(client, token, key, "Login?");
            Assert.Equal(62, completed.Count);
            Assert.Equal(completed.Order(), login["stagePlayInfo"]!["stageClearInfo"]!.AsArray()
                .Select(row => (int)row!["id"]!).Order());

            var info = await Send(client, token, key, "GetStoryInfo?");
            Assert.All(info["themeInfo"]!.AsArray(), theme => Assert.Equal(0, (int)theme!["isLock"]!));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task StandardEpicQuestClaimsExcludeTheDeluxeRewardSlot()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            const string kingClaim = "ClaimEpicQuestRewards?eqgi=15&cKey=king-standard";
            await Send(client, token, key, "StartEpicQuest?eqgi=5&cKey=dark-start");
            await Send(client, token, key, "StartEpicQuest?eqgi=15&cKey=king-start");
            for (var battle = 0; battle < 5; battle++)
                await Play(client, token, key, 450101, $"epic-claim-{battle}");

            var dark = await Send(client, token, key, "ClaimEpicQuestRewards?eqgi=5&cKey=dark-standard");
            Assert.Equal(20, (int)dark["eqHero"]!["lv"]!);
            Assert.Equal(4500002, (int)Quest(dark)["eqi"]!);
            Assert.Empty(dark["attachedItemList"]!.AsArray());
            var king = await Send(client, token, key, kingClaim);
            Assert.Equal(20, (int)king["eqHero"]!["lv"]!);
            Assert.Equal(1, (int)king["rewardChannel"]!);
            Assert.Equal(201, (int)king["rewardType"]!);
            Assert.Equal(295, (int)king["rewardValue"]!);
            Assert.Equal(20, (int)king["rewardQTY"]!);
            Assert.Contains(king["eqsrList"]!.AsArray(), row => (int?)row?["eqgi"] == 15);
            Assert.Equal(5500002, (int)king["eqInfo"]!["eqList"]![1]!["eqi"]!);
            Assert.Empty(king["attachedItemList"]!.AsArray());
            Assert.True(JsonNode.DeepEquals(king, await Send(client, token, key, kingClaim)));
            var login = await Send(client, token, key, "Login?");
            Assert.DoesNotContain(login["inventory"]!.AsArray(), row => (int?)row?["id"] is 8347 or 1000239);

            await Play(client, token, key, 280101, "epic-memory");
            login = await Send(client, token, key, "Login?");
            var ticket = Assert.Single(login["inventory"]!.AsArray(), row => (int?)row?["id"] == 2001);
            var sweepRequest = $"UseItem?isn={ticket!["isn"]}&itemType=301&stageID=280101&ticketCount=2&cKey=epic-sweep";
            var sweep = await Send(client, token, key, sweepRequest);
            Assert.Equal(2, (int)sweep["clearTicketUseCnt"]!);
            Assert.Equal((long)ticket["qty"]! - 2, (long)sweep["qty"]!);
            Assert.False(sweep.ContainsKey("fInfo"));
            Assert.True(JsonNode.DeepEquals(sweep, await Send(client, token, key, sweepRequest)));
            login = await Send(client, token, key, "Login?");
            Assert.Equal(3, (int)FindClear(login, 280101)["cc"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task EpicCollectionClaimKeepsPartsAndEnqueuesExactlyOneRewardAcrossRestart()
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key;
            JsonObject claimed;
            const string claim = "GetEpicQuestCollectionReward?collectionID=10106&cKey=collection";
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "collection-fixture",
                    (account, _) =>
                    {
                        account.Progress.RemoveAll(row => row.Name == "eqcpList");
                        account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "eqcpList",
                            ValueJson = """
                                [{"partsID":1010601,"qty":5,"unknown":17},{"partsID":1010602,"qty":175},
                                 {"partsID":1010603,"qty":10}]
                                """ });
                        return new GameMasterMutation<bool>(true, "");
                    });
                var before = await Send(client, token, key, "Login?");
                claimed = await Send(client, token, key, claim);
                Assert.Equal(10106, (int)claimed["collectionID"]!);
                Assert.Equal(10106, (int)Assert.Single(claimed["eqcrList"]!.AsArray())!);
                Assert.True(JsonNode.DeepEquals(before["eqcpList"], claimed["eqcpList"]));
            }
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(claimed, await Send(client, token, key, claim)));
                var login = await Send(client, token, key, "Login?");
                Assert.True(JsonNode.DeepEquals(claimed["eqcrList"], login["eqcrList"]));
                Assert.True(JsonNode.DeepEquals(claimed["eqcpList"], login["eqcpList"]));
                var mail = Assert.Single((await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray())!;
                Assert.Equal(1110, (int)mail["aID"]!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task BothStoryBoxesUsePublishedPoolsAndReplayTheOriginalDraw()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var content = server.Services.GetRequiredService<WarContent>();
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "story-box-fixture",
                (account, _) =>
                {
                    account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 99001,
                        ItemId = 4010001, ItemType = 300, Quantity = 1, DetailsJson = "{}" });
                    account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 99002,
                        ItemId = 4020001, ItemType = 300, Quantity = 1, DetailsJson = "{}" });
                    return new GameMasterMutation<bool>(true, "");
                });
            foreach (var (box, serial, candidates) in new[] { (4010001, 99001, 102), (4020001, 99002, 123) })
            {
                Assert.Equal(candidates, content.StoryBoxDraws[box].Length);
                var request = $"UseItem?itemType=300&isn={serial}&cnt=1&cKey=story-box-{box}";
                var opened = await Send(client, token, key, request);
                var attachment = Assert.Single(opened["attachedItemList"]!.AsArray())!;
                Assert.Contains(content.StoryBoxDraws[box], reward =>
                    reward.Type == (int)attachment["type"]! && reward.Value == (int)attachment["value"]! &&
                    reward.Quantity == (int)attachment["qty"]!);
                Assert.True(JsonNode.DeepEquals(opened, await Send(client, token, key, request)));
            }
            var login = await Send(client, token, key, "Login?");
            Assert.DoesNotContain(login["inventory"]!.AsArray(), row => (long?)row?["isn"] is 99001 or 99002);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task EpicResearchCanUseTwoMaterialsAndPriceOnlyTheShortfall()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "research-fixture",
                (account, _) =>
                {
                    account.Balances.Single(balance => balance.Resource == "gcashFree").Amount = 100;
                    account.Balances.Single(balance => balance.Resource == "gcoin").Amount = 300_000;
                    account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "eqInfo",
                        ValueJson = """
                            {"isEnableEpicQuest":1,"eqList":[
                              {"eqgi":2,"eqi":4200014,"eqcv":1,"eqv":"0","eqv2":"0","isComplete":0},
                              {"eqgi":0,"eqi":4000004,"eqcv":300000,"eqv":"0","eqv2":"0","isComplete":0}]}
                            """ });
                    foreach (var (serial, item, count) in new[] { (99001, 1020003, 248), (99002, 10199002, 497) })
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = serial, ItemId = item,
                            ItemType = 100, Quantity = count, DetailsJson = "{}" });
                    return new GameMasterMutation<bool>(true, "");
                });
            var login = await Send(client, token, key, "Login?");
            var cash = (long)login["ugi"]!["gcashFree"]!;
            const string request = "ResearchEpicQuest?eqgi=2&eqrpISN=99001&eqrpISN2=99002&useCash=1&cKey=research";
            var result = await Send(client, token, key, request);
            Assert.Equal(cash - 7, (long)result["ugi"]!["gcashFree"]!);
            Assert.Equal(0, (long)result["qty"]!);
            Assert.Equal(0, (long)result["qty2"]!);
            Assert.Equal(1, (int)Quest(result)["isComplete"]!);
            Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, request)));
            const string refresh = "ChangeFarmingRewardHero?cKey=epic-spend";
            Assert.True(JsonNode.DeepEquals(await Send(client, token, key, refresh),
                await Send(client, token, key, refresh)));
            var achievements = await Send(client, token, key, "GetAchievementList?");
            Assert.Equal("15000", (string?)achievements["eqInfo"]!["eqList"]![1]!["eqv"]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task DispatchUnlockAndDynamicEpisodePersistFromBattleAndDialogue()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var assign = await Send(client, token, key, "DispatchHeroes?chapter=1&dispatchList=1:3&cKey=assign");
            Assert.Equal(3, (int)assign["dispatchChapter"]!["dispatchHeroList"]![0]!["heroGroupId"]!);
            var first = await Play(client, token, key, 540101, "dispatch-first");
            Assert.Equal(19001010, (int)first["updatedAchievementList"]![0]!["achID"]!);
            var seed = server.Services.GetRequiredService<HeroGrowthContent>().Summons[16].Hero;
            var form = (long)seed["id"]!;
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "test-team", (account, _) =>
            {
                account.Characters.Add(new AccountCharacter
                {
                    AccountId = account.Id, CharacterId = form, Level = 1, Experience = 0, DetailsJson = seed.ToJsonString()
                });
                return new GameMasterMutation<bool>(true, "");
            });
            await Send(client, token, key,
                $"ChangeDeck?heroID={form},1061000126,1041000726,0,0,0,0,0,0,0,0,0,0,0,0&curDeck=1&startIdx=0,0,0,0,0&cKey=dispatch-team");
            for (var chapter = 1; chapter <= 4; chapter++)
                for (var stage = 1; stage <= (chapter == 4 ? 2 : 5); stage++)
                {
                    if (chapter == 1 && stage == 1) continue;
                    var id = 540000 + chapter * 100 + stage;
                    var clear = await Play(client, token, key, id, $"dispatch-{id}",
                        dispatchResult: "&totalRemainHP=84&survivedHeroCount=2");
                    if (id == 540102)
                    {
                        var objectives = clear["updatedAchievementList"]!.AsArray();
                        Assert.Contains(objectives, row => (int?)row?["achID"] == 19001040);
                        Assert.Contains(objectives, row => (int?)row?["achID"] == 19001050);
                        Assert.Contains(objectives, row => (int?)row?["achID"] == 19001060);
                    }
                    if (id == 540103)
                    {
                        var objective = server.Services.GetRequiredService<WarContent>().DispatchObjectives[id]
                            .Single(target => target.Condition == 80);
                        Assert.Contains(clear["updatedAchievementList"]!.AsArray(), row => (int?)row?["achID"] == objective.Id);
                        Assert.Contains(clear["updatedAchievementList"]!.AsArray(), row => (int?)row?["achID"] == 19001070);
                    }
                }
            var start = await Send(client, token, key, "StartDynamicStoryEpisode?episodeID=10101&cKey=episode-first");
            Assert.Equal(10101, (int)start["startEpisodeID"]!);
            await Send(client, token, key, "GetDynamicStoryInfo?");
            var battleRequest = "FinishDynamicStoryEpisode?episodeID=10101&cKey=episode-finish";
            var battle = await Send(client, token, key, battleRequest);
            Assert.Equal(10101, (int)battle["completeEpisodeID"]!);
            var group = Assert.Single(battle["dynamicReward"]!.AsObject()).Value!;
            Assert.Contains(group["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == 9801);
            Assert.Contains(group["updateItemList"]!.AsArray(), row => (int?)row?["id"] == 9801);
            Assert.Contains(group["attachEmblemList"]!.AsArray(), row => (int?)row?["emblemID"] == 32000001);
            Assert.True(JsonNode.DeepEquals(battle, await Send(client, token, key, battleRequest)));
            var repeatedFinish = await Send(client, token, key, "FinishDynamicStoryEpisode?episodeID=10101");
            Assert.False(repeatedFinish.ContainsKey("dynamicReward"));
            await Send(client, token, key, "StartDynamicStoryEpisode?episodeID=10102&cKey=dialogue-start");
            var dialogueRequest = "FinishDynamicStoryEpisode?episodeID=10102&cKey=dialogue-finish";
            var dialogue = await Send(client, token, key, dialogueRequest);
            Assert.Equal(10102, (int)dialogue["completeEpisodeID"]!);
            Assert.True(JsonNode.DeepEquals(dialogue, await Send(client, token, key, dialogueRequest)));
            var login = await Send(client, token, key, "Login?");
            Assert.Equal(1, (int)FindClear(login, 540402)["cc"]!);
            Assert.Contains(login["achievementList"]!["progressList"]!.AsArray(),
                row => (int?)row?["achID"] == 19001010);
            Assert.True(JsonNode.DeepEquals(assign["dispatchChapter"], login["dispatchChapterList"]![0]));
            Assert.Equal(new[] { 10101, 10102 },
                login["dynamicStoryInfo"]!["dynamicStory"]![0]!["episode"]!.AsArray().Select(row => (int)row!["episodeID"]!));
            foreach (var id in new[] { 10103, 10104, 10105, 10201, 10202, 10203 })
            {
                await Send(client, token, key, $"StartDynamicStoryEpisode?episodeID={id}&cKey=begin-{id}");
                await Send(client, token, key, $"FinishDynamicStoryEpisode?episodeID={id}&cKey=end-{id}");
            }
            var challenge = await Play(client, token, key, 650201, "dynamic-challenge");
            Assert.Equal(10204, (int)challenge["completeEpisodeID"]!);
            Assert.Equal(20, (int)challenge["dynamicStoryInfo"]!["cashBox"]!);
            Assert.Contains(challenge["dynamicStoryInfo"]!["dynamicStory"]![0]!["episode"]!.AsArray(),
                row => (int?)row?["episodeID"] == 10204 && (int?)row?["clearCount"] == 1);
            var failed = await Play(client, token, key, 650202, "dynamic-fail", finished: false);
            Assert.False(failed.ContainsKey("dynamicStoryInfo"));
            var next = await Play(client, token, key, 650202, "dynamic-next");
            Assert.Equal(10205, (int)next["completeEpisodeID"]!);
            Assert.Equal(40, (int)next["dynamicStoryInfo"]!["cashBox"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ApprovedDropsAndDispatchExperienceAreSavedByRealBattleAndSweepRoutes()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory, _ => 0);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "war-rules-test",
                (account, _) =>
                {
                    account.Balances.Single(x => x.Resource == "ge").Amount = 1000;
                    account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 99001,
                        ItemId = 2051, ItemType = 316, Quantity = 20, DetailsJson = "{}" });
                    var progress = account.Progress.Single(x => x.Name == "stagePlayInfo");
                    var clears = JsonNode.Parse(progress.ValueJson)!;
                    clears["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 540804, ["cc"] = 1, ["br"] = 3 });
                    progress.ValueJson = clears.ToJsonString();
                    var profile = account.Progress.Single(x => x.Name == "accountInfo");
                    var value = JsonNode.Parse(profile.ValueJson)!;
                    value["dispatchLevel"] = 30;
                    value["dispatchExp"] = 101527;
                    profile.ValueJson = value.ToJsonString();
                    Add("dispatchChapterList", """[{"no":8,"dispatchHeroList":[{"slotNo":1,"heroGroupId":3}]}]""");
                    Add("dispatchHeroScores", """[{"heroGroupId":3,"score":1976750}]""");
                    return new GameMasterMutation<bool>(true, "");

                    void Add(string name, string valueJson) => account.Progress.Add(
                        new AccountProgress { AccountId = account.Id, Name = name, ValueJson = valueJson });
                });
            var dispatch = await Play(client, token, key, 540805, "confirmed-dispatch");
            Assert.Equal(499, (int)dispatch["addDispatchExp"]!);
            Assert.Equal(400, (int)dispatch["addDispatchExpBonusRate"]!);
            Assert.Equal(102026, (long)dispatch["dispatchExp"]!);

            var dimension = await Play(client, token, key, 450101, "target-dimension");
            Assert.Single(dimension["rewardhero"]!.AsArray());
            var theme = await Play(client, token, key, 280101, "epic-part");
            var part = Assert.Single(theme["collectedPartsList"]!.AsArray())!;
            Assert.Equal(1, (int)part["qty"]!);
            var login = await Send(client, token, key, "Login?");
            var ticket = Assert.Single(login["inventory"]!.AsArray(), row => (int?)row?["id"] == 2001)!;
            var request = $"UseItem?isn={ticket["isn"]}&itemType=301&stageID=450101&ticketCount=20" +
                "&hiddenTicketISN=99001&cKey=target-limit";
            var sweep = await Send(client, token, key, request);
            var entries = sweep["clearTicketRewardList"]!.AsArray();
            Assert.Equal(19, entries.Count(row => row!["rewardhero"]!.AsArray().Count == 1));
            Assert.Empty(entries[^1]!["rewardhero"]!.AsArray());
            Assert.All(entries, row => Assert.Single(row!["bonusHiddenItems"]!.AsArray()));
            Assert.Equal(20, (int)sweep["isHiddenOpenCount"]!);
            Assert.Equal(0, (long)sweep["hiddenTicketQty"]!);
            Assert.True(JsonNode.DeepEquals(sweep, await Send(client, token, key, request)));
            Assert.Equal(102026, (long)login["accountInfo"]!["dispatchExp"]!);
            Assert.Contains(login["eqcpList"]!.AsArray(), row => (int?)row?["partsID"] == (int)part["partsID"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task PointWarProductsActivateOnMailClaimAndKeepTheirRewardsOnRestart()
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key;
            JsonObject extra;
            const string additional = "GetEpicQuestAdditionalReward?eqgi=15&questID=5500001&cKey=deluxe-icon";
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var initial = await Send(client, token, key, "Login?");
                var box = initial["dynamicStoryInfo"]!.DeepClone();
                box["cashBox"] = 600;
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "war-paid-test",
                    (account, _) =>
                    {
                        ShopPoints.SetBalance(account, 6000);
                        account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "dynamicStoryInfo",
                            ValueJson = box.ToJsonString() });
                        return new GameMasterMutation<bool>(true, "");
                    });
                await Send(client, token, key, "StartEpicQuest?eqgi=15&cKey=paid-epic-start");
                for (var battle = 0; battle < 5; battle++) await Play(client, token, key, 450101, $"paid-epic-{battle}");
                await Send(client, token, key, "ClaimEpicQuestRewards?eqgi=15&cKey=paid-epic-standard");

                await Send(client, token, key, "BuyGoods?goodsID=194214&purchseQty=1&cKey=order-deluxe");
                await Send(client, token, key, "BuyGoods?goodsID=92030001&purchseQty=1&cKey=order-chest");
                var pending = await Send(client, token, key, "Login?");
                var points = Assert.Single(pending["inventory"]!.AsArray(), item => (int?)item?["id"] == 365)!;
                Assert.Equal(1702, (long)points["qty"]!);
                Assert.DoesNotContain(pending["termServiceList"]?.AsArray() ?? [],
                    row => (int?)row?["abilityID"] == 11138);
                Assert.Equal(600, (int)pending["dynamicStoryInfo"]!["cashBox"]!);
                var mails = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                var deluxe = Assert.Single(mails, row => (int?)row?["mNo"] == 194214)!;
                var chest = Assert.Single(mails, row => (int?)row?["mNo"] == 92030001)!;
                var deluxeClaim = $"AcquireMailItem?mailNo={deluxe["no"]}&chosenType=0&pickItemID=-1&cKey=claim-deluxe";
                var activated = await Send(client, token, key, deluxeClaim);
                Assert.Equal(17532, (int)activated["packageID"]!);
                Assert.Contains(activated["termServiceList"]!.AsArray(), row => (int?)row?["abilityID"] == 11138);
                Assert.True(JsonNode.DeepEquals(activated, await Send(client, token, key, deluxeClaim)));
                var opened = await Send(client, token, key,
                    $"AcquireMailItem?mailNo={chest["no"]}&chosenType=0&pickItemID=-1&cKey=claim-chest");
                Assert.Equal(0, (int)opened["dynamicStoryInfo"]!["cashBox"]!);
                Assert.Equal((long)pending["ugi"]!["gcashFree"]! + 600, (long)opened["ugi"]!["gcashFree"]!);
                extra = await Send(client, token, key, additional);
                Assert.Equal(8347, (int)extra["addRewardRet"]!["attachedItemList"]![0]!["value"]!);
                Assert.Contains(extra["repIconList"]!.AsArray(), icon => (int?)icon == 8347);
            }
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(extra, await Send(client, token, key, additional)));
                var saved = await Send(client, token, key, "Login?");
                Assert.Equal(0, (int)saved["dynamicStoryInfo"]!["cashBox"]!);
                Assert.Contains(saved["termServiceList"]!.AsArray(), row => (int?)row?["abilityID"] == 11138);
                var mails = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                var hero = Assert.Single(mails, row => (int?)row?["aID"] == 1029606)!;
                var gotHero = await Send(client, token, key,
                    $"AcquireMailItem?mailNo={hero["no"]}&chosenType=0&pickItemID=-1&cKey=deathbird");
                Assert.Equal(296, (int)gotHero["newHeroList"]![0]!["gid"]!);
                Assert.Equal(6, (int)gotHero["newHeroList"]![0]!["grade"]!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static readonly MffPacketCodec Codec = new();

    private static string TemporaryDirectory() => Path.Combine(Path.GetTempPath(), "mff-war-web", Guid.NewGuid().ToString("N"));

    private static JsonNode Quest(JsonObject response) => response["eqInfo"]!["eqList"]![0]!;

    private static JsonNode FindClear(JsonObject login, int stage) => login["stagePlayInfo"]!["stageClearInfo"]!.AsArray()
        .Single(row => (int?)row?["id"] == stage)!;

    private static async Task<(string Token, string Key)> CreateAccountAsync(WarServer server, HttpClient client)
    {
        await server.Services.GetRequiredService<IAccountAdministration>().CreateAsync("War HTTP");
        using var prelogin = await client.PostAsync("/NM/PreLogin", new StringContent(""));
        prelogin.EnsureSuccessStatusCode();
        var desc = JsonNode.Parse(Codec.ReadResponse(await prelogin.Content.ReadAsByteArrayAsync(), null, false))!["desc"]!;
        var session = (string)desc["sessID"]!;
        return (session[..^8], session[^8..] + ((string)desc["cID"]!)[^8..]);
    }

    private static async Task<JsonObject> Play(HttpClient client, string token, string key, int stage,
        string attempt, bool finished = true, string dispatchResult = "")
    {
        var started = await Send(client, token, key, $"StartStages?stageID={stage}&useEnergy=1&cKey={attempt}");
        var request = $"FinishStages?stageID={stage}&gameKey={started["gameKey"]}&finished={(finished ? 1 : 0)}&rank=3&clearTime=75{dispatchResult}";
        var result = await Send(client, token, key, request);
        Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, request)));
        return result;
    }

    private static async Task<JsonObject> Send(HttpClient client, string token, string key, string request)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Codec.WriteRequest(request, key, token)), "bin");
        using var response = await client.PostAsync("/NM/FF", form);
        response.EnsureSuccessStatusCode();
        var packet = JsonNode.Parse(Codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), key,
            request == "Login?"))!;
        Assert.Equal(0, (int)packet["err"]!);
        return packet["desc"]!.AsObject();
    }

    private sealed class WarServer(string directory, Func<int, int>? draw = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("MFF:DataDirectory", directory);
            if (draw is not null) builder.ConfigureTestServices(services => services.AddSingleton(draw));
        }
    }
}
