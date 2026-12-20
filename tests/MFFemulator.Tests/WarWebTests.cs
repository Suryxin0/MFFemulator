using MFFemulator.Infrastructure.Content;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Theory]
    [InlineData(9911, 350, "ge")]
    [InlineData(9921, 351, "gbp")]
    public async Task RechargeStacksConsumeOnceAndPreserveOverflow(int id, int type, string resource)
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key, request;
            JsonObject result;
            long expected, other;
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                await server.Services.GetRequiredService<IAccountAdministration>().CreateAsync("Other");
                var gm = server.Services.GetRequiredService<GameMasterService>();
                other = (await gm.ReadAccountAsync(2))!.Balances[resource];
                await gm.AdjustItemAsync(1, id, 3);
                var state = (await gm.ReadAccountAsync(1))!;
                expected = state.Balances[resource] + 200;
                var stack = Assert.Single(state.Items, x => x.ItemId == id);
                request = $"UseItem?itemType={type}&isn={stack.InstanceId}&cnt=2&cKey=charge";
                result = await Send(client, token, key, request);
                Assert.Equal(200, (int)result["chargeQty"]!);
                Assert.Equal(stack.Quantity - 2, (long)result["itemQty"]!);
                Assert.Equal(expected, (long)result["ugi"]![resource]!);
                Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, request)));
                await gm.AdjustBalanceAsync(1, resource, 1);
            }
            await using var restart = new WarServer(directory);
            using var second = restart.CreateClient();
            Assert.True(JsonNode.DeepEquals(result, await Send(second, token, key, request)));
            var service = restart.Services.GetRequiredService<GameMasterService>();
            var saved = (await service.ReadAccountAsync(1))!;
            Assert.Equal(expected + 1, saved.Balances[resource]);
            Assert.Equal((long)result["itemQty"]!, Assert.Single(saved.Items, i => i.ItemId == id).Quantity);
            Assert.Equal(other, (await service.ReadAccountAsync(2))!.Balances[resource]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LocalPoolBindsAtOpenWhileExistingGiftAndReceiptSurviveChanges()
    {
        var directory = TemporaryDirectory();
        var path = Path.Combine(directory, LocalRewardPool.FileName);
        const int a = 503008201, b = 503000101;
        try
        {
            string token, key, open, unopened, claim;
            JsonObject old;
            ItemIndexContent index;
            await using (var server = new WarServer(directory))
            {
                index = server.Services.GetRequiredService<ItemIndexContent>();
                var baseline = server.Services.GetRequiredService<LocalRewardPool>().Baseline;
                void Invalid(string field, string json)
                {
                    File.WriteAllText(path, json);
                    var error = Assert.Throws<InvalidDataException>(() => LocalRewardPool.Load(directory, index, baseline));
                    Assert.Contains(field, error.Message);
                }
                var valid = Config(a);
                Invalid("clientVersion", valid.Replace(index.ClientVersion, "older"));
                Invalid("bundleSha256", valid.Replace(index.Source.BundleSha256, "older"));
                Invalid("poolId", valid.Replace("13515", "13516"));
                Invalid("candidates", valid[..valid.IndexOf('[')] + "[]}");
                Invalid("itemId", Config(9911));
                Invalid("weight", valid.Replace("1000000", "-1"));
                Invalid("weight", valid.Replace("1000000", "999999"));
                Invalid("duplicate", valid[..^2] + "," + valid[(valid.IndexOf('[') + 1)..]);
                Invalid("poolId", valid.Insert(1, "\"poolId\":13515,"));
                Invalid("other", valid.Insert(1, "\"other\":0,"));
            }
            string Config(int id) => System.Text.Json.JsonSerializer.Serialize(new
            {
                clientVersion = index.ClientVersion, bundleSha256 = index.Source.BundleSha256, poolId = 13515,
                candidates = new[] { new { itemId = id, weight = 1000000 } }
            });
            static string Acquire(JsonNode box) =>
                $"AcquireMailItem?mailNo={box["no"]}&chosenType=0&pickItemID=-1&cKey=open-{box["no"]}";
            File.WriteAllText(path, Config(a));
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var gm = server.Services.GetRequiredService<GameMasterDelivery>();
                var state = await server.Services.GetRequiredService<GameMasterService>().ReadAccountAsync(1);
                for (var i = 0; i < 2; ++i)
                    Assert.Equal(GrantRoute.Supply, await gm.GrantAsync(1, state!.Generation, 13515));
                var mail = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                Assert.Equal(2, mail.Count);
                open = Acquire(mail[0]!);
                unopened = Acquire(mail[1]!);
                old = await Send(client, token, key, open);
                Assert.Equal(a, (int)old["sendMailItem"]!["value"]!);
                var pending = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                claim = Acquire(Assert.Single(pending, r => (int?)r?["aID"] == a)!);
            }
            File.WriteAllText(path, Config(b));
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(old, await Send(client, token, key, open)));
                await Send(client, token, key, claim);
                var changed = await Send(client, token, key, unopened);
                Assert.Equal(b, (int)changed["sendMailItem"]!["value"]!);
                Assert.True(JsonNode.DeepEquals(changed, await Send(client, token, key, unopened)));
            }
            File.Delete(path);
            await using var restored = new WarServer(directory);
            using var second = restored.CreateClient();
            var pool = restored.Services.GetRequiredService<LocalRewardPool>();
            Assert.False(pool.Overridden);
            Assert.Equal(13, pool.Effective.Length);
            var saved = await restored.Services.GetRequiredService<GameMasterService>().ReadAccountAsync(1);
            Assert.Single(saved!.Items, row => row.ItemId == a);
            var gift = Assert.Single((await Send(second, token, key, "GetMailList?"))["mailList"]!.AsArray())!;
            Assert.Equal(b, (int)gift["aID"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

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
                Assert.Equal((int)contribution["coin"]! - 15_000, (int)reroll["coin"]!);
                Assert.True(JsonNode.DeepEquals(reroll, await Send(client, token, key, change)));
                claimed = await Send(client, token, key, "ClaimEpicQuestRewards?eqgi=0&cKey=epic-claim");
                Assert.Equal(10, (int)claimed["eqHero"]!["lv"]!);
                Assert.Equal(4000002, (int)Quest(claimed)["eqi"]!);
                var energyQuest = await Send(client, token, key, "ClaimEpicQuestRewards?eqgi=2&cKey=energy-epic-claim");
                Assert.Equal(4200002, (int)energyQuest["eqInfo"]!["eqList"]![1]!["eqi"]!);
                const string spendRequest = "StartStages?stageID=450101&useEnergy=1&cKey=energy-quest-battle";
                var spend = await Send(client, token, key, spendRequest);
                // The quest records the discounted energy actually paid (6 -> 4).
                Assert.Equal("4", (string?)spend["eqInfo"]!["eqList"]![1]!["eqv"]);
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
            var index = server.Services.GetRequiredService<ItemIndexContent>();
            var ids = index.Items.ToDictionary(row => row.ItemId);
            var materials = content.StoryPieceRecipes[(1, 1)].Concat(content.StoryPieceRecipes[(1, 2)])
                .GroupBy(row => row.Item).ToArray();
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "story-box-fixture",
                (account, _) =>
                {
                    var serial = 99000;
                    foreach (var material in materials)
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = ++serial,
                            ItemId = material.Key, ItemType = ids[material.Key].ItemType,
                            Quantity = material.Sum(row => row.Quantity), DetailsJson = "{}" });
                    return new GameMasterMutation<bool>(true, "");
                });
            var serials = string.Join(",", Enumerable.Range(99001, materials.Length));
            foreach (var (box, difficulty, candidates) in new[] { (4010001, 1, 102), (4020001, 2, 123) })
            {
                Assert.Equal(candidates, content.StoryBoxDraws[box].Length);
                var combine = $"CombineStoryReward?themeID=1&isns={serials}&difficulty={difficulty}&combineCount=1&cKey=combine-{box}";
                var combined = await Send(client, token, key, combine);
                var attachment = Assert.Single(combined["attachedItemList"]!.AsArray())!;
                Assert.Contains(content.StoryBoxDraws[box], reward =>
                    reward.Type == (int)attachment["type"]! && reward.Value == (int)attachment["value"]! &&
                    reward.Quantity == (int)attachment["qty"]!);
                if ((int)attachment["type"]! == 100)
                    Assert.Contains(combined["updateItemList"]!.AsArray(),
                        row => (int?)row?["id"] == (int)attachment["value"]!);
                Assert.True(JsonNode.DeepEquals(combined, await Send(client, token, key, combine)));
            }
            var login = await Send(client, token, key, "Login?");
            Assert.DoesNotContain(login["inventory"]!.AsArray(), row => (int?)row?["id"] is 4010001 or 4020001);
            Assert.Empty((await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task FairyQueenDeluxeThemeCanBeClaimedActivatedAndSelectedAcrossRestart()
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key;
            const string claim = "GetEpicQuestAdditionalReward?eqgi=13&questID=5300001&cKey=fairy-theme";
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "fairy-deluxe",
                    (account, _) =>
                    {
                        account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "eqInfo",
                            ValueJson = """{"eqList":[{"eqgi":13,"eqi":5300002,"eqcv":1,"isComplete":0}]}""" });
                        account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "termServiceList",
                            ValueJson = """[{"abilityID":11098,"expireTime":4102412400}]""" });
                        return new GameMasterMutation<bool>(true, "");
                    });
                var claimed = await Send(client, token, key, claim);
                Assert.True(JsonNode.DeepEquals(claimed, await Send(client, token, key, claim)));
                var item = Assert.Single(claimed["addRewardRet"]!["updateItemList"]!.AsArray())!;
                Assert.Equal(800, (int)item["type"]!);
                Assert.Equal(14009, (int)item["id"]!);
                var before = await Send(client, token, key, "GetPowerSavingThemeList?");
                Assert.Equal("14001", (string?)before["themeList"]);
                var use = $"UseItem?itemType=800&isn={item["isn"]}";
                var activated = await Send(client, token, key, use);
                Assert.Equal(14009, (int)activated["themeID"]!);
                Assert.Equal(0, (long)activated["qty"]!);
                Assert.True(JsonNode.DeepEquals(activated, await Send(client, token, key, use)));
                foreach (var theme in new[] { 14009, 14001, 14009 })
                    Assert.Equal(theme, (int)(await Send(client, token, key, $"SetPowerSavingTheme?themeID={theme}"))["themeID"]!);
            }
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                var saved = await Send(client, token, key, "Login2?");
                Assert.Equal("14001,14009", (string?)saved["themeList"]);
                Assert.Equal(14009, (int)saved["currThemeID"]!);
                var login = await Send(client, token, key, "Login?");
                Assert.DoesNotContain(login["inventory"]!.AsArray(), row => (int?)row?["id"] == 14009);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task StoryDrawsRecoverAsSuppliesThenGrantOneActualItemAcrossRestart()
    {
        var directory = TemporaryDirectory();
        int[] pools = [1069, 1777, 13100, 13101, 13515];
        try
        {
            string token, key;
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var content = server.Services.GetRequiredService<ItemPackageContent>();
                foreach (var pool in pools) Assert.Equal(1_000_000, content.Draws[pool].Sum(x => x.Weight));
                Assert.Equal(13, content.Draws[13515].Length);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "old-campaign",
                    (a, _) =>
                    {
                        foreach (var pool in pools)
                            a.Items.Add(new AccountItem { AccountId = a.Id, InstanceId = 90000 + pool, ItemType = 300,
                                ItemId = pool, Quantity = 1, DetailsJson = "{}" });
                        return new GameMasterMutation<bool>(true, "");
                    });
            }
            var granted = new List<int>();
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                var rows = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                foreach (var id in pools)
                {
                    var box = Assert.Single(rows, r => (int?)r?["aID"] == id)!;
                    Assert.Equal(300, (int)box["aType"]!);
                    var open = $"AcquireMailItem?mailNo={box["no"]}&chosenType=0&pickItemID=-1&cKey=open-{id}";
                    var result = await Send(client, token, key, open);
                    Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, open)));
                    var prize = (int)result["sendMailItem"]!["value"]!;
                    granted.Add(prize);
                    var gift = Assert.Single((await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray(),
                        r => (int?)r?["sType"] == 35 && (int?)r?["aID"] == prize)!;
                    var claim = $"AcquireMailItem?mailNo={gift["no"]}&chosenType=0&pickItemID=-1&cKey=gift-{id}";
                    Assert.True(JsonNode.DeepEquals(await Send(client, token, key, claim), await Send(client, token, key, claim)));
                }
            }
            await using var restarted = new WarServer(directory);
            using var second = restarted.CreateClient();
            Assert.Empty((await Send(second, token, key, "GetMailList?"))["mailList"]!.AsArray());
            var state = await restarted.Services.GetRequiredService<IGameMasterStore>().ReadGameMasterStateAsync(1);
            Assert.NotNull(state);
            Assert.DoesNotContain(state.Items, x => pools.Contains(x.ItemId));
            foreach (var group in granted.GroupBy(x => x))
                Assert.Equal(group.Count(), state.Items.Where(x => x.ItemId == group.Key).Sum(x => x.Quantity));
            Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "*.db"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RecoverLegacyRewardBoxesPreservesHistoryAndOnlyMovesUnconsumedCopies()
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key;
            const string historical = """{"desc":{"oldItemSerial":99002}}""";
            const string database = "mff.db";
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "old-boxes",
                    (account, now) =>
                    {
                        foreach (var (serial, id, qty, details) in new[]
                        {
                            (99001, 13010, 1, "{}"), (99002, 4010001, 2, "{}"), (99003, 4020001, 1, "{}"),
                            (99004, 13010, 1, """{"unknown":"retain"}"""),
                        })
                            account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = serial,
                                ItemId = id, ItemType = 300, Quantity = qty, DetailsJson = details });
                        account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "mailboxMessages",
                            ValueJson = $$"""[{"no":7000000000000000000,"sType":1,"st":{{now - 1}},"aType":100,"aQty":2,"aID":13010,"kt":2147483647,"mNo":0,"unknown":"retain"}]""" });
                        account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "mailboxSequence",
                            ValueJson = "7000000000000000000" });
                        return new GameMasterMutation<bool>(true, "");
                    });
                var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using var db = await factory.CreateDbContextAsync();
                db.HeroGrowthReceipts.Add(new HeroGrowthReceipt
                    { AccountId = 1, Generation = 0, RequestKey = "legacy-box-purchase", ValueJson = historical });
                await db.SaveChangesAsync();
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER fail_box_delete BEFORE DELETE ON Items BEGIN SELECT RAISE(ABORT, 'injected failure'); END;
                    """);
                var mailbox = server.Services.GetRequiredService<MailboxService>();
                var sources = server.Services.GetRequiredService<ItemPackageContent>().NonInventoryDraws;
                var backupFolder = Path.Combine(directory, "backups");
                await Assert.ThrowsAsync<DbUpdateException>(() => RewardBoxMigration.MoveLegacyBoxesAsync(db,
                    mailbox, sources, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), backupFolder));
                Assert.Equal(4, await db.Items.CountAsync(row => row.InstanceId >= 99001));
                Assert.DoesNotContain(await db.Progress.Select(row => row.Name).ToArrayAsync(), key => key == "inventorySerial");
                var restoredPath = Path.Combine(directory, "restored.db");
                await using (var backup = new SqliteConnection($"Data Source={Directory.GetFiles(backupFolder, "*.db").Single()};Pooling=False"))
                await using (var restoredConnection = new SqliteConnection($"Data Source={restoredPath};Pooling=False"))
                {
                    await backup.OpenAsync();
                    await restoredConnection.OpenAsync();
                    backup.BackupDatabase(restoredConnection);
                }
                await using var restored = new GameDbContext(new DbContextOptionsBuilder<GameDbContext>()
                    .UseSqlite($"Data Source={restoredPath};Pooling=False").Options);
                Assert.Equal(4, await restored.Items.CountAsync(row => row.InstanceId >= 99001));
                Assert.Equal(historical, (await restored.HeroGrowthReceipts.SingleAsync(row => row.RequestKey == "legacy-box-purchase")).ValueJson);
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_box_delete");
            }

            for (var restart = 0; restart < 2; restart++)
            {
                await using var server = new WarServer(directory);
                using var client = server.CreateClient();
                var mail = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                Assert.Equal(6, mail.Count);
                var dispatch = mail.Where(row => (int?)row?["aID"] == 13010).ToArray();
                Assert.Equal(3, dispatch.Length);
                Assert.All(dispatch, row =>
                {
                    Assert.Equal(300, (int)row!["aType"]!);
                    Assert.Equal(110, (int)row["sType"]!);
                    Assert.Equal(1, (int)row["aQty"]!);
                });
                Assert.Equal("retain", (string?)dispatch.Single(row => (long?)row?["no"] == 7_000_000_000_000_000_000)!["unknown"]);
                Assert.DoesNotContain(mail, row => (int?)row?["aID"] is 4010001 or 4020001);
                var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using var db = await factory.CreateDbContextAsync();
                var leftover = Assert.Single(await db.Items.Where(row => row.InstanceId >= 99001).ToArrayAsync());
                Assert.Equal(99004, leftover.InstanceId);
                Assert.Equal(historical, (await db.HeroGrowthReceipts.SingleAsync(row => row.RequestKey == "legacy-box-purchase")).ValueJson);
            }
            Assert.True(File.Exists(Path.Combine(directory, database)));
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
                              {"eqgi":0,"eqi":4000004,"eqcv":300000,"eqv":"285000","eqv2":"0","isComplete":0}]}
                            """ });
                    foreach (var item in account.Items.Where(row => row.ItemId is 1020003 or 10199002).ToArray())
                        account.Items.Remove(item);
                    foreach (var (serial, item, count) in new[] { (99001, 1020003, 248), (99002, 10199002, 497) })
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = serial, ItemId = item,
                            ItemType = item == 10199002 ? 101 : 102, Quantity = count, DetailsJson = "{}" });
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
            var spent = await Send(client, token, key, refresh);
            var immediately = spent["eqInfo"]!["eqList"]![1]!;
            Assert.Equal("300000", (string?)immediately["eqv"]);
            Assert.Equal(1, (int)immediately["isComplete"]!);
            Assert.True(JsonNode.DeepEquals(spent, await Send(client, token, key, refresh)));
            foreach (var view in new[] { "GetAchievementList?", "Login?" })
            {
                var current = (await Send(client, token, key, view))["eqInfo"]!["eqList"]![1]!;
                Assert.Equal("300000", (string?)current["eqv"]);
                Assert.Equal(1, (int)current["isComplete"]!);
            }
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
                        ItemId = 2051, ItemType = 316, Quantity = 23, DetailsJson = "{}" });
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
            Assert.Equal(3, (long)sweep["hiddenTicketQty"]!);
            Assert.True(JsonNode.DeepEquals(sweep, await Send(client, token, key, request)));
            const string hiddenStart = "StartStages?stageID=450101&useEnergy=1&hiddenTicketISN=99001&cKey=";
            var abandoned = await Send(client, token, key, hiddenStart + "quit");
            Assert.Equal(2, (long)abandoned["hiddenTicketQty"]!);
            Assert.Equal(99001, (long)abandoned["ticketIsn"]!);
            Assert.Equal(2, (long)abandoned["ticketQty"]!);
            Assert.True(JsonNode.DeepEquals(abandoned, await Send(client, token, key, hiddenStart + "quit")));
            var startedFailure = await Send(client, token, key, hiddenStart + "failed");
            Assert.Equal(1, (long)startedFailure["hiddenTicketQty"]!);
            var failure = await Send(client, token, key,
                $"FinishStages?stageID=450101&gameKey={startedFailure["gameKey"]}&finished=0&rank=0");
            Assert.False(failure.ContainsKey("bonusHiddenItems"));
            Assert.Equal(99001, (long)failure["hiddenTicketISN"]!);
            Assert.Equal(1, (long)failure["hiddenTicketQty"]!);
            var startedWin = await Send(client, token, key, hiddenStart + "won");
            Assert.Equal(0, (long)startedWin["hiddenTicketQty"]!);
            var finish = $"FinishStages?stageID=450101&gameKey={startedWin["gameKey"]}&finished=1&rank=3";
            var won = await Send(client, token, key, finish);
            Assert.Single(won["bonusHiddenItems"]!.AsArray());
            Assert.True(JsonNode.DeepEquals(won, await Send(client, token, key, finish)));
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
                const string orderChest = "BuyGoods?goodsID=92030001&purchseQty=1&cKey=order-chest";
                var boughtChest = await Send(client, token, key, orderChest);
                Assert.Equal(0, (int)boughtChest["dynamicStoryInfo"]!["cashBox"]!);
                Assert.True(JsonNode.DeepEquals(boughtChest, await Send(client, token, key, orderChest)));
                var pending = await Send(client, token, key, "Login?");
                var points = Assert.Single(pending["inventory"]!.AsArray(), item => (int?)item?["id"] == 365)!;
                Assert.Equal(1702, (long)points["qty"]!);
                Assert.DoesNotContain(pending["termServiceList"]?.AsArray() ?? [],
                    row => (int?)row?["abilityID"] == 11138);
                Assert.Equal(0, (int)pending["dynamicStoryInfo"]!["cashBox"]!);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "box-accrued",
                    (account, _) =>
                    {
                        var story = account.Progress.Single(row => row.Name == "dynamicStoryInfo");
                        var value = JsonNode.Parse(story.ValueJson)!;
                        value["cashBox"] = 20;
                        story.ValueJson = value.ToJsonString();
                        return new GameMasterMutation<bool>(true, "");
                    });
                var mails = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                var deluxe = Assert.Single(mails, row => (int?)row?["mNo"] == 194214)!;
                var chest = Assert.Single(mails, row => (int?)row?["mNo"] == 92030001)!;
                var deluxeClaim = $"AcquireMailItem?mailNo={deluxe["no"]}&chosenType=0&pickItemID=-1&cKey=claim-deluxe";
                var activated = await Send(client, token, key, deluxeClaim);
                Assert.Equal(17532, (int)activated["packageID"]!);
                Assert.Contains(activated["termServiceList"]!.AsArray(), row => (int?)row?["abilityID"] == 11138);
                var attendance = await Send(client, token, key, "AttendanceInfo?");
                Assert.Contains(attendance["termServiceList"]!.AsArray(), row => (int?)row?["abilityID"] == 11138);
                Assert.True(JsonNode.DeepEquals(activated, await Send(client, token, key, deluxeClaim)));
                var opened = await Send(client, token, key,
                    $"AcquireMailItem?mailNo={chest["no"]}&chosenType=0&pickItemID=-1&cKey=claim-chest");
                Assert.Equal(20, (int)opened["dynamicStoryInfo"]!["cashBox"]!);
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
                Assert.Equal(20, (int)saved["dynamicStoryInfo"]!["cashBox"]!);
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

    [Fact]
    public async Task DispatchStoreAndPassiveClaimKeepTheirStateAcrossRestart()
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key;
            JsonObject lastClaim;
            const string claimRequest = "DispatchRewardGet?chapter=1&cKey=passive";
            await using (var server = new WarServer(directory, limit => limit - 1))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "dispatch-test",
                    (account, now) =>
                    {
                        account.Balances.Single(row => row.Resource == "gcashFree").Amount = 100_000;
                        account.Balances.Single(row => row.Resource == "gcoin").Amount = 10_000_000;
                        var profile = account.Progress.Single(row => row.Name == "accountInfo");
                        var state = JsonNode.Parse(profile.ValueJson)!;
                        state["dispatchLevel"] = 1;
                        state["dispatchExp"] = 390;
                        profile.ValueJson = state.ToJsonString();
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 99010,
                            ItemId = 46, ItemType = 601, Quantity = 100_000, DetailsJson = "{}" });
                        account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "dispatchChapterList",
                            ValueJson = $$"""[{"no":1,"lastRewardTimestamp":{{now - 1200}},"dispatchHeroList":[{"slotNo":1,"heroGroupId":3}]}]""" });
                        return new GameMasterMutation<bool>(true, "");
                    });
                var scores = await Send(client, token, key, "EnhancedHeroScoreList?");
                Assert.Contains(scores["scoreList"]!.AsArray(), row => (int?)row?["heroGroupId"] == 3);
                lastClaim = await Send(client, token, key, claimRequest);
                Assert.Contains(lastClaim["reward"]!["attachedItemList"]!.AsArray(),
                    row => (int?)row?["type"] == 3 && (int?)row?["qty"] == 4000);
                var levelUp = await Play(client, token, key, 540101, "dispatch-level");
                Assert.Equal(1, (int)levelUp["dispatchLevelReward"]!["isSendMail"]!);
                var mailbox = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                var upgrade = Assert.Single(mailbox, row => (int?)row?["aID"] == 13010)!;
                Assert.Equal(300, (int)upgrade["aType"]!);
                Assert.Equal(110, (int)upgrade["sType"]!);
                var openUpgrade = $"AcquireMailItem?mailNo={upgrade["no"]}&chosenType=0&pickItemID=-1&cKey=dispatch-box";
                var drawn = await Send(client, token, key, openUpgrade);
                Assert.True(JsonNode.DeepEquals(drawn, await Send(client, token, key, openUpgrade)));
                var result = drawn["sendMailItem"]!;
                var gift = Assert.Single((await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray(),
                    row => (int?)row?["sType"] == 35 && (int?)row?["aID"] == (int)result["value"]!)!;
                await Send(client, token, key, $"AcquireMailItem?mailNo={gift["no"]}&chosenType=0&pickItemID=-1&cKey=dispatch-gift");
                var store = await Send(client, token, key, "DementionStoreInfo?");
                Assert.Equal(6, store["storeItemList"]!.AsArray().Count);
                var selected = store["storeItemList"]!.AsArray().Take(3).Select(value => (int)value!).ToArray();
                foreach (var goods in selected)
                {
                    var purchase = $"BuyShieldGoods?goodsID={goods}&storeVersion={store["storeVersion"]}&specialItem=0&cKey=store-{goods}";
                    store = await Send(client, token, key, purchase);
                    Assert.True(JsonNode.DeepEquals(store, await Send(client, token, key, purchase)));
                }
                Assert.Equal(50_000, (long)store["sspg"]!);
                const string refresh = "ChangeShieldGoodsList?useToken=0&cKey=free-store";
                var refreshed = await Send(client, token, key, refresh);
                Assert.Equal(0, (int)refreshed["freeRenew"]!);
                Assert.True(JsonNode.DeepEquals(refreshed, await Send(client, token, key, refresh)));
                var paid = await Send(client, token, key, "ChangeShieldGoodsList?useToken=1&cKey=paid-store");
                Assert.Equal(9, (int)paid["renew"]!);
            }
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(lastClaim, await Send(client, token, key, claimRequest)));
                var saved = await Send(client, token, key, "DementionStoreInfo?");
                Assert.Equal(9, (int)saved["renew"]!);
                Assert.Equal(0, (int)saved["freeRenew"]!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task StoryPiecesAndHiddenRoomRewardOnlyOnce()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory, _ => 0);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "story-test",
                (account, _) =>
                {
                    account.Balances.Single(row => row.Resource == "ge").Amount = 1000;
                    account.Balances.Single(row => row.Resource == "gcoin").Amount = 100_000;
                    var progress = account.Progress.Single(row => row.Name == "stagePlayInfo");
                    var value = JsonNode.Parse(progress.ValueJson)!;
                    foreach (var id in new[] { 540305, 490803 })
                        value["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = id, ["cc"] = 1, ["br"] = 3 });
                    progress.ValueJson = value.ToJsonString();
                    for (var index = 0; index < 9; index++)
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 99020 + index,
                            ItemId = 9421 + index, ItemType = 125, Quantity = index == 0 ? 10 : 2, DetailsJson = "{}" });
                    return new GameMasterMutation<bool>(true, "");
                });
            var serials = Uri.EscapeDataString(Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(
                string.Join(",", Enumerable.Range(99020, 9)))));
            var combine = $"CombineStoryReward?themeID=1&isns={serials}&difficulty=1&combineCount=2&cKey=combine";
            var box = await Send(client, token, key, combine);
            Assert.Equal(9, box["materialItems"]!.AsArray().Count);
            Assert.Equal(2, box["attachedItemList"]!.AsArray().Count);
            Assert.All(box["attachedItemList"]!.AsArray(), row => Assert.NotEqual(300, (int)row!["type"]!));
            Assert.True(JsonNode.DeepEquals(box, await Send(client, token, key, combine)));
            var compose = await Send(client, token, key,
                "ComposeStoryShard?themeID=1&difficulty=1&isn=99020&randomType=2&count=1&exchangeID=9422&cKey=compose");
            Assert.Equal(9422, (int)compose["attachList"]![0]!["value"]!);

            const string open = "OpenStoryHidden?grade=1&cKey=hidden-open";
            var opened = await Send(client, token, key, open);
            Assert.Equal(0, (int)opened["remainOpenCnt"]!);
            Assert.True(JsonNode.DeepEquals(opened, await Send(client, token, key, open)));
            var room = opened["storyHiddenInfo"]!;
            var id = (string)room["hdHash"]!;
            var chapter = (int)room["hdID"]! / 100;
            var list = await Send(client, token, key, "GetStoryHiddenList?");
            Assert.Equal(id, (string)Assert.Single(list["storyHiddenList"]!.AsArray())!["hdHash"]!);
            var team = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("3"));
            var completed = 0;
            for (var attempt = 0; attempt < 10 && completed == 0; attempt++)
            {
                var stage = 610000 + chapter * 100 + Math.Min(attempt + 1, 6);
                var start = $"StartStoryHidden?hdHash={id}&stageID={stage}&heroes={team}&cKey=room-{attempt}";
                var battle = await Send(client, token, key, start);
                Assert.True(JsonNode.DeepEquals(battle, await Send(client, token, key, start)));
                var finish = $"FinishStoryHidden?hdHash={id}&stageID={stage}&gameKey={battle["gameKey"]}&finished=1";
                var result = await Send(client, token, key, finish);
                Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, finish)));
                if (attempt == 0) Assert.NotEmpty(result["firstRewardList"]!.AsArray());
                completed = (int)result["pointClearCnt"]!;
            }
            Assert.Equal(1, completed);
            var completedRoom = (await Send(client, token, key, $"GetStoryHiddenInfo?hdHash={id}"))["storyHiddenInfo"]!;
            var points = (int)completedRoom["hdPoint"]!;
            var count = (int)completedRoom["myInfo"]!["clearCnt"]!;
            var revisit = 610001 + chapter * 100;
            var repeat = await Send(client, token, key,
                $"StartStoryHidden?hdHash={id}&stageID={revisit}&heroes={team}&cKey=room-after-100");
            var repeated = await Send(client, token, key,
                $"FinishStoryHidden?hdHash={id}&stageID={revisit}&gameKey={repeat["gameKey"]}&finished=1");
            Assert.Equal(points, (int)repeated["storyHiddenInfo"]!["hdPoint"]!);
            Assert.Equal(count + 1, (int)repeated["storyHiddenInfo"]!["myInfo"]!["clearCnt"]!);
            Assert.Equal(1, (int)repeated["pointClearCnt"]!);
            Assert.Equal(0, (int)repeated["isSendMail"]!);
            Assert.NotEmpty(repeated["attachedItemList"]!.AsArray());
            const string daily = "GetStoryHiddenDailyReward?cKey=room-daily";
            var claimed = await Send(client, token, key, daily);
            Assert.Equal(1, (int)claimed["dailyPointReward"]!);
            Assert.Contains(claimed["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == 1270001);
            Assert.True(JsonNode.DeepEquals(claimed, await Send(client, token, key, daily)));
            var login = await Send(client, token, key, "Login2?");
            Assert.Equal(1, (int)login["dailyPointReward"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task EpicStarterAgentExperienceAndSharedStageLimitsUseTargetRules()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var content = server.Services.GetRequiredService<WarContent>();
            var heroForms = server.Services.GetRequiredService<HigherGrowthContent>();
            var agent = server.Services.GetRequiredService<HeroGrowthContent>();
            var xp = (long)(await Send(client, token, key, "Login?"))["aro"]!["agge"]!;
            foreach (var group in new[] { 1, 2, 13 })
            {
                var hero = heroForms.Heroes[content.EpicChapters[group].StartHero];
                var request = $"StartEpicQuest?eqgi={group}&cKey=starter-{group}";
                var result = await Send(client, token, key, request);
                xp += agent.AgentGrowth[$"{hero.Tier}:{hero.Grade}"];
                Assert.Equal(xp, (long)result["aro"]!["agge"]!);
                Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, request)));
            }
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "epic-limit-test",
                (account, _) =>
                {
                    account.Balances.Single(row => row.Resource == "ge").Amount = 100;
                    var progress = account.Progress.Single(row => row.Name == "stagePlayInfo");
                    var state = JsonNode.Parse(progress.ValueJson)!;
                    foreach (var stage in new[] { 340701, 520701 })
                        state["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = stage, ["cc"] = 1, ["br"] = 3 });
                    progress.ValueJson = state.ToJsonString();
                    return new GameMasterMutation<bool>(true, "");
                });
            Assert.Equal(1, (int)(await Play(client, token, key, 340701, "first"))["todayStagePlayCount"]!);
            var inv = (await Send(client, token, key, "Login?"))["inventory"]!.AsArray();
            var ticket = Assert.Single(inv, item => (int?)item?["id"] == 2001)!;
            var sweep = $"UseItem?stageID=340701&itemType=301&isn={ticket["isn"]}&ticketCount=1&cKey=epic-limit-sweep";
            Assert.Equal(2, (int)(await Send(client, token, key, sweep))["todayStagePlayCount"]!);
            Assert.Equal(1, (int)(await Play(client, token, key, 520701, "another-theme"))["todayStagePlayCount"]!);
            var rows = (await Send(client, token, key, "Login?"))["stagePlayInfo"]!["todayStagePlayCountList"]!.AsArray();
            Assert.Contains(rows, row => (int?)row?["id"] == 340701 && (int?)row?["pc"] == 2);
            Assert.Contains(rows, row => (int?)row?["id"] == 520701 && (int?)row?["pc"] == 1);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CrystalPackagesAndLegendChallengeUseAccountEntitlementsAndPersistRewards()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory, _ => 0);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var initial = await Send(client, token, key, "Login?");
            var content = server.Services.GetRequiredService<WarContent>();
            var challenge = content.Episodes.Values.Single(row => row.Stage == 660105);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "legend-test",
                (account, _) =>
                {
                    account.Balances.Single(row => row.Resource == "gcashFree").Amount = 20_000;
                    account.Balances.Single(row => row.Resource == "ge").Amount = 1000;
                    ShopPoints.SetBalance(account, 100);
                    var story = initial["dynamicStoryInfo"]!.DeepClone();
                    var chapters = story["dynamicStory"]!.AsArray();
                    var rows = content.Episodes.Values.Where(row => row.Story == challenge.Story && row.Id != challenge.Id)
                        .Select(row => (JsonNode)new JsonObject { ["episodeID"] = row.Id, ["clearCount"] = 1, ["plusReward"] = 0 });
                    chapters.Clear();
                    chapters.Add(new JsonObject { ["storyID"] = challenge.Story, ["episode"] = new JsonArray(rows.ToArray()) });
                    account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "dynamicStoryInfo",
                        ValueJson = story.ToJsonString() });
                    return new GameMasterMutation<bool>(true, "");
                });
            var starter = await Send(client, token, key, "StartEpicQuest?eqgi=7&cKey=epic-7");
            Assert.Equal(1024326, (int)starter["eqHero"]!["id"]!);
            Assert.Equal(60, (int)starter["eqHero"]!["lv"]!);
            Assert.Equal(6, (int)starter["eqHero"]!["aLv"]!);
            foreach (var (goods, package, ability) in new[] { (194213, 17531, 11138), (194203, 7727, 11104),
                         (194189, 6869, 11068) })
            {
                await Send(client, token, key, $"BuyGoods?goodsID={goods}&purchseQty=1&cKey=crystal-{goods}");
                var mails = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                var mail = Assert.Single(mails, row => (int?)row?["mNo"] == goods)!;
                var claim = $"AcquireMailItem?mailNo={mail["no"]}&chosenType=0&pickItemID=-1&cKey=claim-{goods}";
                var activated = await Send(client, token, key, claim);
                Assert.Equal(package, (int)activated["packageID"]!);
                Assert.Contains(activated["termServiceList"]!.AsArray(), row => (int?)row?["abilityID"] == ability);
                Assert.True(JsonNode.DeepEquals(activated, await Send(client, token, key, claim)));
            }
            var gated = await Send(client, token, key, "StartEpicQuest?eqgi=9&cKey=epic-9");
            Assert.Contains(gated["eqInfo"]!["eqList"]!.AsArray(), row => (int?)row?["eqgi"] == 9);
            var first = await Play(client, token, key, 660105, "legend-clear");
            Assert.Equal(4, (int)first["todayRemainHeroMapCount"]!);
            Assert.Contains(first["getItems"]!.AsArray(), row => (int?)row?["itemID"] == 1000272);
            Assert.NotNull(first["dynamicReward"]!["2"]);
            var login = await Send(client, token, key, "Login?");
            Assert.Equal(4_350, (long)login["ugi"]!["gcashFree"]!);
            var points = Assert.Single(login["inventory"]!.AsArray(), row => (int?)row?["id"] == 365)!;
            Assert.Equal(100, (long)points["qty"]!);
            var ticket = Assert.Single(login["inventory"]!.AsArray(), row => (int?)row?["id"] == 2001)!;
            var request = $"UseItem?stageID=660105&itemType=301&isn={ticket["isn"]}&ticketCount=5&cKey=legend-sweep";
            var sweep = await Send(client, token, key, request);
            Assert.Equal(0, (int)sweep["todayRemainHeroMapCount"]!);
            Assert.Equal(120, (int)sweep["dynamicStoryInfo"]!["cashBox"]!);
            var last = sweep["clearTicketRewardList"]!.AsArray()[^1]!;
            Assert.DoesNotContain(last["getItems"]!.AsArray(), row => (int?)row?["itemID"] == 1000272);
            Assert.True(JsonNode.DeepEquals(sweep, await Send(client, token, key, request)));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(194203, 7727)]
    [InlineData(194202, 7695)]
    public async Task LegendPackageClaimGrantsClearedEpisodeExtrasWithoutReplay(int goods, int package)
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key, claim;
            JsonObject received;
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var initial = await Send(client, token, key, "GetDynamicStoryInfo?");
                await PrepareLegendCatchupAsync(server, initial, activated: false);
                Assert.Equal(0, (int)LegendEpisode(await Send(client, token, key, "GetDynamicStoryInfo?"), 10101)["plusReward"]!);
                await Send(client, token, key, $"BuyGoods?goodsID={goods}&purchseQty=1&cKey=legend-catchup");
                var mail = Assert.Single((await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray(),
                    row => (int?)row?["mNo"] == goods)!;
                Assert.Equal(0, (int)LegendEpisode(await Send(client, token, key, "GetDynamicStoryInfo?"), 10101)["plusReward"]!);
                claim = $"AcquireMailItem?mailNo={mail["no"]}&chosenType=0&pickItemID=-1&cKey=activate-catchup";
                received = await Send(client, token, key, claim);
                Assert.Equal(package, (int)received["packageID"]!);
                var term = Assert.Single(received["newTermService"]!.AsArray())!;
                Assert.Equal(11104, (int)term["newAbilityID"]!);
                Assert.Equal(1, (int)term["newAbilityValue"]!);
                Assert.True((long)term["newAbilityExpireTime"]! > (long)term["newAbilityRewardTime"]!);
                var material = Assert.Single(received["dynamicPlusRewardList"]!.AsArray())!;
                Assert.Equal(9802, (int)material["value"]!);
                Assert.Equal(10, (int)material["qty"]!);
                Assert.Contains(received["updateItemList"]!.AsArray(), row => (int?)row?["id"] == 9802);
                var badges = received["attachEmblemList"]!.AsArray();
                Assert.Equal(2, badges.Count);
                Assert.Contains(badges, row => (int?)row?["emblemID"] == 32000020);
                Assert.Contains(received["newMailList"]!.AsArray(), row => (int?)row?["id"] == 2410);
                foreach (var episode in new[] { 10101, 10102, 10103, 10705, 10710 })
                {
                    var progress = LegendEpisode(received, episode);
                    Assert.Equal(1, (int)progress["plusReward"]!);
                    Assert.Equal(2, (int)progress["clearCount"]!);
                }
                Assert.Equal(0, (int)LegendEpisode(received, 10104)["plusReward"]!);
                Assert.True(JsonNode.DeepEquals(received, await Send(client, token, key, claim)));
            }
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(received, await Send(client, token, key, claim)));
                Assert.Equal(1, (int)LegendEpisode(await Send(client, token, key, "GetDynamicStoryInfo?"), 10705)["plusReward"]!);
                Assert.Single((await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray(),
                    row => (int?)row?["aID"] == 2410);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task FirstLegendVisitRecoversAlreadyActivatedPackageExtrasByMailOnlyOnce()
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key;
            JsonArray remaining;
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var initial = await Send(client, token, key, "GetDynamicStoryInfo?");
                await PrepareLegendCatchupAsync(server, initial, activated: true);
                Assert.Empty((await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray());
                var legend = await Send(client, token, key, "GetDynamicStoryInfo?");
                Assert.Equal(1, (int)LegendEpisode(legend, 10101)["plusReward"]!);
                Assert.Equal(2, (int)LegendEpisode(legend, 10101)["clearCount"]!);
                Assert.Equal(0, (int)LegendEpisode(legend, 10104)["plusReward"]!);
                var mail = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                Assert.Equal(4, mail.Count);
                Assert.Single(mail, row => (int?)row?["aID"] == 9802 && (int?)row?["aQty"] == 10);
                Assert.Single(mail, row => (int?)row?["aID"] == 2410 && (int?)row?["aType"] == 307);
                var emblem = mail.First(row => (int?)row?["aID"] == 32000020)!;
                var emblemRequest = $"AcquireMailItem?mailNo={emblem["no"]}&chosenType=0&pickItemID=-1&cKey=legend-recovered-emblem";
                var claimed = await Send(client, token, key, emblemRequest);
                Assert.Equal(32000020, (int)Assert.Single(claimed["attachEmblemList"]!.AsArray())!["emblemID"]!);
                Assert.True(JsonNode.DeepEquals(claimed, await Send(client, token, key, emblemRequest)));
                remaining = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
                Assert.Equal(3, remaining.Count);
            }
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                var legend = await Send(client, token, key, "GetDynamicStoryInfo?");
                Assert.Equal(1, (int)LegendEpisode(legend, 10705)["plusReward"]!);
                Assert.True(JsonNode.DeepEquals(remaining, (await Send(client, token, key, "GetMailList?"))["mailList"]));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static Task<bool> PrepareLegendCatchupAsync(WarServer server, JsonObject initial, bool activated) =>
        server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "legend-catchup-fixture",
            (account, _) =>
            {
                account.Balances.Single(row => row.Resource == "gcashFree").Amount = 10_000;
                ShopPoints.SetBalance(account, 5_000);
                var state = initial["dynamicStoryInfo"]!.DeepClone();
                state["dynamicStory"] = JsonNode.Parse("""
                    [{"storyID":1,"episode":[
                        {"episodeID":10101,"clearCount":2,"plusReward":0},
                        {"episodeID":10102,"clearCount":2,"plusReward":0},
                        {"episodeID":10103,"clearCount":2,"plusReward":1},
                        {"episodeID":10104,"clearCount":0,"plusReward":0},
                        {"episodeID":10705,"clearCount":2,"plusReward":0},
                        {"episodeID":10710,"clearCount":2,"plusReward":0}]}]
                    """);
                account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "dynamicStoryInfo",
                    ValueJson = state.ToJsonString() });
                if (activated)
                    account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "termServiceList",
                        ValueJson = """[{"abilityID":11104,"expireTime":4102412400,"value":1}]""" });
                return new GameMasterMutation<bool>(true, "");
            });

    private static JsonObject LegendEpisode(JsonObject response, int episode) =>
        response["dynamicStoryInfo"]!["dynamicStory"]![0]!["episode"]!.AsArray().OfType<JsonObject>()
            .Single(row => (int?)row["episodeID"] == episode);

    private static readonly MffPacketCodec Codec = new();

    private static string TemporaryDirectory() => Path.Combine(Path.GetTempPath(), "mff-war-web", Guid.NewGuid().ToString("N"));

    private static JsonNode Quest(JsonObject response) => response["eqInfo"]!["eqList"]![0]!;

    private static JsonNode FindClear(JsonObject login, int stage) => login["stagePlayInfo"]!["stageClearInfo"]!.AsArray()
        .Single(row => (int?)row?["id"] == stage)!;

    private static async Task<(string Token, string Key)> CreateAccountAsync(WebApplicationFactory<Program> server, HttpClient client)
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
            request is "Login?" or "Login2?"))!;
        Assert.Equal(0, (int)packet["err"]!);
        return packet["desc"]!.AsObject();
    }

    private sealed class WarServer(string directory, Func<int, int>? draw = null, TimeProvider? clock = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("MFF:DataDirectory", directory);
            if (clock is not null) builder.ConfigureTestServices(services => services.AddSingleton(clock));
            if (draw is not null) builder.ConfigureTestServices(services => services.AddSingleton(draw));
        }
    }
}
