using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Shadowland;
using MFFemulator.Game.Story;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task ShadowlandRegularWinsUnlockInfiniteAndChallengeWithoutSeededClears()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory, _ => 0, new BattleClock(3));
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var rules = server.Services.GetRequiredService<ShadowlandContent>();
            var growth = server.Services.GetRequiredService<HeroGrowthContent>();
            var roster = await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1,
                "shadowland-full-climb-test", (account, _) =>
                {
                    var owned = account.Characters.Select(hero => (int)JsonNode.Parse(hero.DetailsJson)!["gid"]!).ToHashSet();
                    foreach (var group in growth.Summons.Keys.Order().Where(group => !owned.Contains(group))
                                 .Take(rules.LastRegularFloor + 1 - owned.Count))
                    {
                        var details = growth.Summons[group].Hero.DeepClone().AsObject();
                        var id = (long)details["id"]!;
                        var level = (int)details["lv"]!;
                        foreach (var field in new[] { "id", "lv", "exp" }) details.Remove(field);
                        account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = id, Level = level,
                            DetailsJson = details.ToJsonString() });
                        owned.Add(group);
                    }
                    return new GameMasterMutation<int[]>(owned.Order().ToArray(), "");
                });
            var initial = await Send(client, token, key, "GetShadowLandInfo?");
            Assert.Equal(0, (int)initial["slcf"]!);
            Assert.Empty(initial["suhl"]!.AsArray());
            for (var floor = 1; floor <= rules.LastRegularFloor; floor++)
            {
                var stage = rules.Regular[floor].Stages[0];
                var start = await Send(client, token, key,
                    $"StartShadowLand?floor={floor}&step={stage.Step}&stageID={stage.Id}&heroIDList={ShadowlandTeam(roster![floor - 1])}&cKey=sl-climb-{floor}");
                var result = await Send(client, token, key,
                    $"FinishShadowLand?floor={floor}&stageID={stage.Id}&gameKey={start["gameKey"]}&finishType=1");
                Assert.Equal(floor, (int)result["slcf"]!);
            }

            var next = rules.LastRegularFloor + 1;
            var offered = (await Send(client, token, key, $"GetShadowLandStage?floor={next}"))["sfil"]![0]!;
            var infiniteStage = (int)offered["pi"]!["stageID"]!;
            Assert.Contains(infiniteStage, rules.InfiniteStages.Keys);
            var infinite = await Send(client, token, key,
                $"StartShadowLandInfinite?floor={next}&stageID={infiniteStage}&heroIDList={ShadowlandTeam(roster![next - 1])}&cKey=sl-climb-infinite");
            var completed = await Send(client, token, key,
                $"FinishShadowLandInfinite?floor={next}&stageID={infiniteStage}&gameKey={infinite["gameKey"]}&finishType=1&aliveHero=1");
            Assert.Equal(next, (int)completed["slcf"]!);

            var challengeStage = Assert.Single(rules.Challenge[1].Stages);
            var challenge = await Send(client, token, key,
                $"StartShadowLandChallenge?floor=1&stageID={challengeStage.Id}&heroList={ShadowlandTeam(roster[0])}&cKey=sl-climb-challenge");
            var challenged = await Send(client, token, key,
                $"FinishShadowLandChallenge?floor=1&stageID={challengeStage.Id}&gameKey={challenge["gameKey"]}&finishType=1");
            Assert.Equal(1, (int)challenged["clearFloor"]!);
            var saved = (await Send(client, token, key, "Login?"))["stagePlayInfo"]!;
            Assert.Equal(next, (int)saved["slcf"]!);
            Assert.Equal(1, (int)saved["challengeFloor"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ShadowlandWeeklyHistoryCanSkipEarnedFloorAndRetainsLifetimeReward()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string token, key, finished, skip;
            long account, ticket, ticketQuantity;
            int stage;
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                account = await server.Services.GetRequiredService<IAccountAdministration>().CreateAsync("Other");
                var gm = server.Services.GetRequiredService<GameMasterService>();
                var initial = (await gm.ReadAccountAsync(1))!;
                var clearTicket = Assert.Single(initial.Items, row => row.ItemType == 301);
                ticket = clearTicket.InstanceId;
                ticketQuantity = clearTicket.Quantity;
                var overview = await Send(client, token, key, "GetShadowLandInfo?");
                var nextWeek = new DateTimeOffset(2026, 12, 25, 1, 0, 0, TimeSpan.Zero);
                Assert.Equal(nextWeek.ToUnixTimeSeconds(), (long)overview["nwrt"]!);
                var floor = (await Send(client, token, key, "GetShadowLandStage?floor=1"))["sfil"]![0]!["pi"]!;
                Assert.Equal(new[] { 1, 2, 3 }, floor["sil"]!.AsArray().Select(node => (int)node!));

                var rules = server.Services.GetRequiredService<ShadowlandContent>();
                stage = rules.Regular[1].Stages[0].Id;
                var start = $"StartShadowLand?floor=1&step=1&stageID={stage}&heroIDList={ShadowlandTeam(3)}&cKey=sl-start";
                var started = await Send(client, token, key, start);
                Assert.True(JsonNode.DeepEquals(started, await Send(client, token, key, start)));
                finished = $"FinishShadowLand?floor=1&step=1&stageID={stage}&gameKey={started["gameKey"]}&finishType=1";
                var result = await Send(client, token, key, finished);
                Assert.Equal(1, (int)result["slcf"]!);
                Assert.Equal(2901, (int)result["fr"]!["value"]!);
                Assert.Contains(result["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == rules.TokenItem);
                Assert.Equal(1, (int)Assert.Single(result["collectionReward"]!.AsArray())!["qty"]!);
                Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, finished)));
                Assert.Equal(ticketQuantity, Assert.Single((await gm.ReadAccountAsync(1))!.Items, row => row.InstanceId == ticket).Quantity);
                var login = (await Send(client, token, key, "Login?"))["stagePlayInfo"]!;
                Assert.Equal(3, (int)Assert.Single(login["suhl"]!.AsArray())!);
                var renewed = await Send(client, token, key, "RenewData?");
                Assert.Equal(3, (int)Assert.Single(renewed["suhl"]!.AsArray())!);

                clock.Now = nextWeek;
                login = (await Send(client, token, key, "Login?"))["stagePlayInfo"]!;
                Assert.Empty(login["suhl"]!.AsArray());
                Assert.Equal(0, (int)login["slcf"]!);
                Assert.Equal(1, (int)login["slplfc"]!);
                renewed = await Send(client, token, key, "RenewData?");
                Assert.Empty(renewed["suhl"]!.AsArray());
                Assert.Equal(0, (int)renewed["slcf"]!);
                overview = await Send(client, token, key, "GetShadowLandInfo?");
                Assert.Equal(0, (int)overview["slcf"]!);
                Assert.Equal(1, (int)overview["slhfc"]!);
                Assert.Equal(1, (int)overview["slplfc"]!);
                Assert.Equal("3", (string)overview["prevInfo"]![0]!["hIDs"]!);
                Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, finished)));
                skip = $"SkipShadowLand?startFloor=1&endFloor=1&autoRunClearTicketISN={ticket}&cKey=sl-skip";
                var swept = await Send(client, token, key, skip);
                Assert.Equal(1, (int)swept["lastSkipFloor"]!);
                Assert.Equal(ticketQuantity - rules.Regular[1].Stages[0].ClearTickets, (long)swept["clearTicket"]!["qty"]!);
                var floorResult = Assert.Single(swept["clearFloorInfo"]!.AsArray())!;
                Assert.Equal(1, (int)Assert.Single(floorResult["collectionReward"]!.AsArray())!["qty"]!);
                Assert.True(JsonNode.DeepEquals(swept, await Send(client, token, key, skip)));
            }

            await using var restart = new WarServer(directory, _ => 0, clock);
            using var resumed = restart.CreateClient();
            var restored = await Send(resumed, token, key, "GetShadowLandInfo?");
            Assert.Equal(1, (int)restored["slcf"]!);
            Assert.Equal(stage, (int)restored["sfil"]![0]!["pi"]!["stageID"]!);
            var relogin = (await Send(resumed, token, key, "Login?"))["stagePlayInfo"]!;
            Assert.Equal(3, (int)Assert.Single(relogin["suhl"]!.AsArray())!);
            var replayed = await Send(resumed, token, key, skip);
            var service = restart.Services.GetRequiredService<GameMasterService>();
            var saved = (await service.ReadAccountAsync(1))!;
            var rulesAfterRestart = restart.Services.GetRequiredService<ShadowlandContent>();
            Assert.Equal((long)replayed["clearTicket"]!["qty"]!, Assert.Single(saved.Items, row => row.InstanceId == ticket).Quantity);
            Assert.Equal(ticketQuantity - rulesAfterRestart.Regular[1].Stages[0].ClearTickets,
                Assert.Single(saved.Items, row => row.InstanceId == ticket).Quantity);
            Assert.DoesNotContain((await service.ReadAccountAsync(account))!.Items, row => row.ItemId == rulesAfterRestart.TokenItem);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(109)]
    public async Task ShadowlandSweepUsesCurrentStarsOnPriorLineupsAndGrantsEachExtraRewardOnce(int draw)
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            var rolls = 0;
            await using var server = new WarServer(directory, limit =>
            {
                if (limit != 110) return 0;
                rolls++;
                return draw;
            }, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var rules = server.Services.GetRequiredService<ShadowlandContent>();
            var quest = Assert.IsType<ShadowlandQuest>(rules.Quest);
            var groups = await SetRosterGrade(quest.MinimumGrade - 1);
            Assert.Equal(6, groups.Length);
            IReadOnlyList<int>[] lineups = [groups[..3], groups[3..5]];
            for (var index = 0; index < lineups.Length; index++)
            {
                var floor = index + 1;
                var stage = rules.Regular[floor].Stages[0];
                var team = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(string.Join(',', lineups[index]))));
                var opened = await Send(client, token, key,
                    $"StartShadowLand?floor={floor}&step={stage.Step}&stageID={stage.Id}&heroIDList={team}&cKey=sl-sweep-team-{floor}");
                var won = await Send(client, token, key,
                    $"FinishShadowLand?floor={floor}&gameKey={opened["gameKey"]}&finishType=1");
                Assert.Equal(floor, (int)won["slcf"]!);
                Assert.Null(won["qr"]);
            }

            clock.Now = DateTimeOffset.FromUnixTimeSeconds(ShadowlandService.NextReset(clock.Now.ToUnixTimeSeconds()));
            await SetRosterGrade(quest.MinimumGrade);
            var gm = server.Services.GetRequiredService<GameMasterService>();
            var before = (await gm.ReadAccountAsync(1))!.Items;
            var ticket = Assert.Single(before, row => row.ItemType == 301);
            var initialGold = (long)(await Send(client, token, key, "Login?"))["ugi"]!["gcoin"]!;
            var request = $"SkipShadowLand?startFloor=1&endFloor=3&autoRunClearTicketISN={ticket.InstanceId}&cKey=sl-sweep-quest";
            var result = await Send(client, token, key, request);
            Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, request)));
            Assert.Equal(1, rolls);
            Assert.Equal(2, (int)result["lastSkipFloor"]!);
            var spent = rules.Regular[1].Stages[0].ClearTickets + rules.Regular[2].Stages[0].ClearTickets;
            Assert.Equal(ticket.Quantity - spent, (long)result["clearTicket"]!["qty"]!);
            var rows = result["clearFloorInfo"]!.AsArray();
            Assert.Equal(2, rows.Count);
            var qr = Assert.IsType<JsonObject>(rows[0]!["qr"]);
            Assert.Null(rows[1]!["qr"]);
            Assert.Single(rows[0]!["attachedItemList"]!.AsArray(), item => JsonNode.DeepEquals(item, qr));
            var reward = quest.Candidates[draw];
            Assert.Equal(reward.Type, (int)qr["type"]!);
            Assert.Equal(reward.Value, (int)qr["value"]!);
            Assert.Equal(reward.Quantity, (int)qr["qty"]!);
            var goldReward = rows.SelectMany(row => row!["attachedItemList"]!.AsArray())
                .Where(reward => (int?)reward?["type"] == 3).Sum(reward => (long)reward!["qty"]!);
            Assert.Equal(initialGold + goldReward, (long)(await Send(client, token, key, "Login?"))["ugi"]!["gcoin"]!);
            var after = (await gm.ReadAccountAsync(1))!.Items;
            Assert.Equal(ticket.Quantity - spent, Assert.Single(after, row => row.InstanceId == ticket.InstanceId).Quantity);
            if (reward.Type == 100)
                Assert.Equal(before.Where(row => row.ItemId == reward.Value).Sum(row => row.Quantity) + reward.Quantity,
                    after.Where(row => row.ItemId == reward.Value).Sum(row => row.Quantity));

            Task<int[]> SetRosterGrade(int grade) => server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1,
                "shadowland-sweep-quest-test", (account, _) =>
                {
                    var groups = new List<int>();
                    foreach (var hero in account.Characters)
                    {
                        var details = JsonNode.Parse(hero.DetailsJson)!;
                        details["grade"] = grade;
                        hero.DetailsJson = details.ToJsonString();
                        groups.Add((int)details["gid"]!);
                    }
                    return new GameMasterMutation<int[]>(groups.Distinct().Order().ToArray(), "");
                });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ShadowlandLoginPreservesSameSeasonLegacyUsedHeroesUntilWeeklyReset()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, _ => 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "shadowland-legacy-test",
                (account, _) =>
                {
                    SeedOrdinaryProgress(account, clock, 1);
                    var entry = account.Progress.Single(row => row.Name == "stagePlayInfo");
                    var value = JsonNode.Parse(entry.ValueJson)!;
                    value["suhl"] = new JsonArray(3);
                    entry.ValueJson = value.ToJsonString();
                    return new GameMasterMutation<bool>(true, "");
                });

            var beforeReset = (await Send(client, token, key, "Login?"))["stagePlayInfo"]!;
            Assert.Equal(3, (int)Assert.Single(beforeReset["suhl"]!.AsArray())!);
            clock.Now = DateTimeOffset.FromUnixTimeSeconds((long)beforeReset["nwrt"]!);
            var afterReset = (await Send(client, token, key, "Login?"))["stagePlayInfo"]!;
            Assert.Empty(afterReset["suhl"]!.AsArray());
            Assert.Equal(0, (int)afterReset["slcf"]!);
            Assert.Equal(1, (int)afterReset["slhfc"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShadowlandOrdinaryAutoConsumesTicketsOnlyForAWinningAttempt(bool activeBenefit)
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, _ => 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var gm = server.Services.GetRequiredService<GameMasterService>();
            var ticket = Assert.Single((await gm.ReadAccountAsync(1))!.Items, row => row.ItemType == 301);
            var content = server.Services.GetRequiredService<ShadowlandContent>();
            await SeedTokenBenefit(server, content, clock, activeBenefit);
            var stage = content.Regular[1].Stages[0];
            var start = $"StartShadowLand?floor=1&step=1&stageID={stage.Id}&heroIDList={ShadowlandTeam(3)}" +
                $"&autoRunCount=1&autoRunClearTicketISN={ticket.InstanceId}";
            string End(JsonObject started, int outcome) =>
                $"FinishShadowLand?floor=1&step=1&stageID={stage.Id}&gameKey={started["gameKey"]}&finishType={outcome}";
            var lost = await Send(client, token, key, start + "&cKey=sl-auto-loss");
            var lostResult = await Send(client, token, key, End(lost, 0));
            Assert.Equal(0, (int)lostResult["slcf"]!);
            Assert.Equal(ticket.Quantity, Assert.Single((await gm.ReadAccountAsync(1))!.Items, row => row.InstanceId == ticket.InstanceId).Quantity);

            var won = await Send(client, token, key, start + "&cKey=sl-auto-win");
            var winResult = await Send(client, token, key, End(won, 1));
            Assert.Equal(1, (int)winResult["slcf"]!);
            var tokens = Assert.Single(winResult["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == content.TokenItem)!;
            Assert.Equal(activeBenefit ? 10 : 5, (int)tokens["qty"]!);
            Assert.Equal(ticket.Quantity - stage.ClearTickets, (long)winResult["clearTicket"]!["qty"]!);
            Assert.True(JsonNode.DeepEquals(winResult, await Send(client, token, key, End(won, 1))));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true, 0)]
    [InlineData(true, true, 109)]
    [InlineData(false, false, 0)]
    public async Task ShadowlandOrdinaryExtraRewardUsesTheQualifiedStartingTeamAndGrantsOnce(bool automatic, bool qualified, int draw)
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, limit => limit == 110 ? draw : 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var content = server.Services.GetRequiredService<ShadowlandContent>();
            var quest = Assert.IsType<ShadowlandQuest>(content.Quest);
            Assert.Equal(90500, quest.Pool);
            Assert.Equal(110, quest.Candidates.Length);
            Assert.Equal(new[] { 23, 24, 25, 26, 35 }, quest.StageTypes);
            var groups = new List<int>();
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "shadowland-quest-test",
                (account, _) =>
                {
                    foreach (var hero in account.Characters.Take(3))
                    {
                        var value = JsonNode.Parse(hero.DetailsJson)!;
                        value["grade"] = groups.Count < 2 || qualified ? quest.MinimumGrade : quest.MinimumGrade - 1;
                        groups.Add((int)value["gid"]!);
                        hero.DetailsJson = value.ToJsonString();
                    }
                    return new GameMasterMutation<bool>(true, "");
                });
            Assert.Equal(3, groups.Distinct().Count());

            var gm = server.Services.GetRequiredService<GameMasterService>();
            var originalItems = (await gm.ReadAccountAsync(1))!.Items;
            var ticket = Assert.Single(originalItems, row => row.ItemType == 301);
            var gold = (long)(await Send(client, token, key, "Login?"))["ugi"]!["gcoin"]!;
            var stage = content.Regular[1].Stages[0];
            var heroes = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(string.Join(',', groups))));
            var start = $"StartShadowLand?floor=1&step=1&stageID={stage.Id}&heroIDList={heroes}";
            if (automatic) start += $"&autoRunCount=1&autoRunClearTicketISN={ticket.InstanceId}";
            var defeat = await Send(client, token, key, start + "&cKey=sl-quest-defeat");
            var lost = await Send(client, token, key,
                $"FinishShadowLand?floor=1&step=1&stageID={stage.Id}&gameKey={defeat["gameKey"]}&finishType=0");
            Assert.Null(lost["qr"]);
            Assert.Equal(gold, (long)lost["ugi"]!["gcoin"]!);

            var attempt = await Send(client, token, key, start + "&cKey=sl-quest-win");
            var finish = $"FinishShadowLand?floor=1&step=1&stageID={stage.Id}&gameKey={attempt["gameKey"]}&finishType=1";
            var won = await Send(client, token, key, finish);
            Assert.Equal(1, (int)won["slcf"]!);
            Assert.True(JsonNode.DeepEquals(won, await Send(client, token, key, finish)));
            var rewards = won["attachedItemList"]!.AsArray();
            if (qualified)
            {
                var reward = quest.Candidates[draw];
                var qr = Assert.IsType<JsonObject>(won["qr"]);
                Assert.Equal(reward.Type, (int)qr["type"]!);
                Assert.Equal(reward.Value, (int)qr["value"]!);
                Assert.Equal(reward.Quantity, (int)qr["qty"]!);
                Assert.Single(rewards, entry => JsonNode.DeepEquals(entry, qr));
                if (reward.Type == 100)
                {
                    var before = originalItems.Where(item => item.ItemId == reward.Value).Sum(item => item.Quantity);
                    var after = (await gm.ReadAccountAsync(1))!.Items.Where(item => item.ItemId == reward.Value).Sum(item => item.Quantity);
                    Assert.Equal(before + reward.Quantity, after);
                }
            }
            else Assert.Null(won["qr"]);
            Assert.Equal(gold + rewards.Where(row => (int?)row?["type"] == 3).Sum(row => (long)row!["qty"]!),
                (long)won["ugi"]!["gcoin"]!);
            Assert.Equal((long)won["ugi"]!["gcoin"]!, (long)(await Send(client, token, key, "Login?"))["ugi"]!["gcoin"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ShadowlandVipRestoresAUsedHeroAndKeepsTheWeeklyResetReceipt()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            long hero = 0;
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "shadowland-vip-test",
                (account, _) =>
                {
                    var vip = account.Progress.SingleOrDefault(row => row.Name == "vip");
                    if (vip is null) account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "vip", ValueJson = "{\"level\":8}" });
                    else
                    {
                        var value = JsonNode.Parse(vip.ValueJson)!;
                        value["level"] = 8;
                        vip.ValueJson = value.ToJsonString();
                    }
                    hero = account.Characters.Single(character => (int?)JsonNode.Parse(character.DetailsJson)?["gid"] == 3).CharacterId;
                    return new GameMasterMutation<bool>(true, "");
                });
            var content = server.Services.GetRequiredService<ShadowlandContent>();
            Assert.Equal(1, content.VipResetAllowances[8]);
            await WinFloor(1);
            var reset = $"ResetHeroShadowLand?heroIDList={ShadowlandTeam(checked((int)hero))}&cKey=sl-vip-reset";
            var restored = await Send(client, token, key, reset);
            Assert.Equal(1, (int)restored["src"]!);
            Assert.Empty(restored["suhl"]!.AsArray());
            Assert.Equal(3, (int)restored["srhl"]![0]!);
            Assert.True(JsonNode.DeepEquals(restored, await Send(client, token, key, reset)));
            await WinFloor(2);
            var info = await Send(client, token, key, "GetShadowLandInfo?");
            Assert.Equal(3, (int)info["suhl"]![0]!);
            Assert.Equal(3, (int)info["srhl"]![0]!);

            async Task WinFloor(int floor)
            {
                var stage = content.Regular[floor].Stages[0].Id;
                var start = await Send(client, token, key,
                    $"StartShadowLand?floor={floor}&step=1&stageID={stage}&heroIDList={ShadowlandTeam(3)}&cKey=sl-vip-{floor}");
                await Send(client, token, key,
                    $"FinishShadowLand?floor={floor}&step=1&stageID={stage}&gameKey={start["gameKey"]}&finishType=1");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ShadowlandChallengeUsesItsOwnRecordAndCanReuseTheTeamOnBothFloors()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, _ => 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var content = server.Services.GetRequiredService<ShadowlandContent>();
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "shadowland-test-unlock",
                (account, _) =>
                {
                    var entry = account.Progress.Single(row => row.Name == "stagePlayInfo");
                    var saved = JsonNode.Parse(entry.ValueJson)!;
                    saved["slhfc"] = content.ChallengeUnlockFloor;
                    entry.ValueJson = saved.ToJsonString();
                    return new GameMasterMutation<bool>(true, "");
                });

            for (var floor = 1; floor <= 2; floor++)
            {
                var stage = content.Challenge[floor].Stages[0].Id;
                var started = await Send(client, token, key,
                    $"StartShadowLandChallenge?floor={floor}&stageID={stage}&heroList={ShadowlandTeam(3)}&cKey=sl-challenge-{floor}");
                var request = $"FinishShadowLandChallenge?gameKey={started["gameKey"]}&finishType=1&clearTime=23";
                var won = await Send(client, token, key, request);
                Assert.Equal(floor, (int)won["clearFloor"]!);
                Assert.NotEmpty(won["attachedItemList"]!.AsArray());
                Assert.True(JsonNode.DeepEquals(won, await Send(client, token, key, request)));
            }
            clock.Now = DateTimeOffset.FromUnixTimeSeconds(ShadowlandService.NextReset(clock.Now.ToUnixTimeSeconds()));
            var overview = await Send(client, token, key, "GetShadowLandInfo?");
            Assert.Equal(2, (int)overview["challengeFloor"]!);
            Assert.Equal(0, (int)overview["slcf"]!);
            Assert.Empty(overview["suhl"]!.AsArray());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ShadowlandHigherOrdinaryFloorsDeliverAndOpenBothApprovedBoxes()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, _ => 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var content = server.Services.GetRequiredService<ShadowlandContent>();
            var groups = Array.Empty<int>();
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "shadowland-reward-test",
                (account, _) =>
                {
                    SeedOrdinaryProgress(account, clock, 31);
                    groups = account.Characters.Select(character => (int)JsonNode.Parse(character.DetailsJson)!["gid"]!)
                        .Distinct().Take(2).ToArray();
                    return new GameMasterMutation<bool>(true, "");
                });

            for (var index = 0; index < 2; index++)
            {
                var floor = 32 + index;
                var pool = 1154 + index;
                var stage = content.Regular[floor].Stages[0];
                var start = await Send(client, token, key,
                    $"StartShadowLand?floor={floor}&step={stage.Step}&stageID={stage.Id}&heroIDList={ShadowlandTeam(groups[index])}&cKey=sl-box-{floor}");
                var result = await Send(client, token, key,
                    $"FinishShadowLand?floor={floor}&step={stage.Step}&stageID={stage.Id}&gameKey={start["gameKey"]}&finishType=1");
                Assert.Contains(result["attachedItemList"]!.AsArray(), row => (int?)row?["value"] == pool && (int?)row?["type"] == 300);
                await OpenShadowlandBox(client, token, key, content, pool);
            }
            Assert.Equal(new[] { 740_000, 200_000, 50_000, 10_000 }, content.Draws[1130].Select(row => row.Weight));
            await OpenShadowlandBox(client, token, key, content, 1130);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ShadowlandRewardPoolsResolveAgainstLoadedMailboxRules()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            var content = server.Services.GetRequiredService<ShadowlandContent>();
            var mailbox = server.Services.GetRequiredService<MailboxService>();
            var floors = content.Regular.Values.Concat(content.Challenge.Values).ToArray();
            var rewards = floors.SelectMany(floor => floor.Stages).SelectMany(stage => stage.Rewards)
                .Concat(floors.Select(floor => floor.FirstReward).OfType<WarReward>())
                .Concat(content.InfiniteFirstRewards.Values.SelectMany(rows => rows)).ToArray();
            var draws = rewards.Where(row => row.Type == 300).Select(row => row.Value).Distinct().ToArray();
            var selectors = rewards.Where(row => row.Type == 307).Select(row => row.Value).Distinct().ToArray();
            Assert.Equal(21, draws.Length);
            Assert.Equal(15, selectors.Length);
            foreach (var draw in draws) mailbox.ValidateRandomPool(draw);

            var account = new Account { Id = 1, Label = "Shadowland selectors", TemplateId = "isolated" };
            foreach (var selector in selectors) mailbox.QueueItemSelector(account, 1, 10, 20, selector);
            Assert.Equal(selectors.Length, MailboxService.Count(account, 15));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(6, 1, 1055)]
    [InlineData(6, 2, 1095)]
    [InlineData(6, 3, 1066)]
    [InlineData(11, 2, 1096)]
    [InlineData(11, 3, 1067)]
    [InlineData(16, 2, 1083)]
    [InlineData(33, 2, 1126)]
    public async Task ShadowlandOrdinaryStageAwardsAndOpensItsConfiguredRewardBox(int floor, int step, int pool)
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, _ => 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "shadowland-stage-box-test",
                (account, _) =>
                {
                    SeedOrdinaryProgress(account, clock, floor - 1);
                    return new GameMasterMutation<bool>(true, "");
                });
            var content = server.Services.GetRequiredService<ShadowlandContent>();
            var stage = content.Regular[floor].Stages.Single(row => row.Step == step);
            var start = await Send(client, token, key,
                $"StartShadowLand?floor={floor}&step={step}&stageID={stage.Id}&heroIDList={ShadowlandTeam(3)}&cKey=sl-box-stage");
            var clear = await Send(client, token, key,
                $"FinishShadowLand?floor={floor}&step={step}&stageID={stage.Id}&gameKey={start["gameKey"]}&finishType=1");
            Assert.Equal(floor, (int)clear["slcf"]!);
            Assert.Contains(clear["attachedItemList"]!.AsArray(), row => (int?)row?["type"] == 300 && (int?)row?["value"] == pool);
            await OpenShadowlandBox(client, token, key, content, pool);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShadowlandInfiniteRerollAndPayoutPersistAcrossRestart(bool activeBenefit)
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string token, key;
            long gold;
            int stage;
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "shadowland-infinite-test",
                    (account, _) =>
                    {
                        SeedOrdinaryProgress(account, clock, 35);
                        account.Balances.Single(balance => balance.Resource == "gcoin").Amount = 200_000;
                        return new GameMasterMutation<bool>(true, "");
                    });
                var rules = server.Services.GetRequiredService<ShadowlandContent>();
                await SeedTokenBenefit(server, rules, clock, activeBenefit);
                Assert.Equal(91, rules.InfiniteStages.Count);
                var first = await Send(client, token, key, "GetShadowLandStage?floor=36");
                var oldStage = (int)first["sfil"]![0]!["pi"]!["stageID"]!;
                Assert.Contains(oldStage, rules.InfiniteStages.Keys);
                var change = "ChangeShadowLandInfiniteStage?floor=36&cKey=sl-change-stage";
                var rerolled = await Send(client, token, key, change);
                Assert.True(JsonNode.DeepEquals(rerolled, await Send(client, token, key, change)));
                stage = (int)rerolled["sfil"]![0]!["pi"]!["stageID"]!;
                Assert.NotEqual(oldStage, stage);
                Assert.Equal(1, (int)rerolled["sfil"]![0]!["pi"]!["changeCnt"]!);
                var second = await Send(client, token, key, "ChangeShadowLandInfiniteStage?floor=36&cKey=sl-change-stage-2");
                Assert.NotEqual(stage, (int)second["sfil"]![0]!["pi"]!["stageID"]!);
                stage = (int)second["sfil"]![0]!["pi"]!["stageID"]!;
                gold = (long)second["ugi"]!["gcoin"]!;
                Assert.Equal(200_000 - 2 * rules.InfiniteChangePrice - rules.InfiniteChangeIncrease, gold);
            }
            await using var restarted = new WarServer(directory, _ => 0, clock);
            using var resumed = restarted.CreateClient();
            var content = restarted.Services.GetRequiredService<ShadowlandContent>();
            var persisted = await Send(resumed, token, key, "GetShadowLandStage?floor=36");
            Assert.Equal(stage, (int)persisted["sfil"]![0]!["pi"]!["stageID"]!);
            Assert.Equal(2, (int)persisted["sfil"]![0]!["pi"]!["changeCnt"]!);
            var run = await Send(resumed, token, key,
                $"StartShadowLandInfinite?floor=36&stageID={stage}&heroIDList={ShadowlandTeam(3)}&cKey=sl-over-floor-start");
            var finish = $"FinishShadowLandInfinite?floor=36&gameKey={run["gameKey"]}&stageID={stage}&finishType=1&aliveHero=1";
            var result = await Send(resumed, token, key, finish);
            Assert.Equal(36, (int)result["slcf"]!);
            Assert.Equal(content.InfiniteTokenPerSurvivor, (int)result["tokenReward"]!["qty"]!);
            if (activeBenefit) Assert.Equal(1, (int)result["specialTokenRewardQty"]!);
            else Assert.Null(result["specialTokenRewardQty"]);
            Assert.Contains(result["fr"]!.AsArray(), row => (int?)row?["type"] == 300 && (int?)row?["value"] == 1710);
            Assert.Empty(result["attachedItemList"]!.AsArray());
            Assert.Equal(gold, (long)result["ugi"]!["gcoin"]!);
            Assert.True(JsonNode.DeepEquals(result, await Send(resumed, token, key, finish)));
            await OpenShadowlandBox(resumed, token, key, content, 1710);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static Task SeedTokenBenefit(WarServer server, ShadowlandContent content, BattleClock clock, bool active)
    {
        var benefit = Assert.IsType<ShadowlandTokenBenefit>(content.TokenBenefit);
        Assert.Equal(11135, benefit.Ability);
        return server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "shadowland-benefit-test",
            (account, _) =>
            {
                var terms = account.Progress.SingleOrDefault(row => row.Name == "termServiceList");
                var values = terms is null ? new JsonArray() : JsonNode.Parse(terms.ValueJson)!.AsArray();
                values.Add(new JsonObject
                {
                    ["abilityID"] = benefit.Ability,
                    ["expireTime"] = clock.Now.ToUnixTimeSeconds() + (active ? 10 : -10),
                });
                if (terms is null)
                    account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "termServiceList", ValueJson = values.ToJsonString() });
                else terms.ValueJson = values.ToJsonString();
                return new GameMasterMutation<bool>(true, "");
            });
    }

    private static void SeedOrdinaryProgress(Account account, BattleClock clock, int floor)
    {
        var entry = account.Progress.Single(row => row.Name == "stagePlayInfo");
        var value = JsonNode.Parse(entry.ValueJson)!;
        value["slcf"] = floor;
        value["slhfc"] = floor;
        value["nwrt"] = ShadowlandService.NextReset(clock.Now.ToUnixTimeSeconds());
        entry.ValueJson = value.ToJsonString();
    }

    private static async Task OpenShadowlandBox(HttpClient client, string token, string key, ShadowlandContent content, int pool)
    {
        var pending = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
        var box = Assert.Single(pending, row => (int?)row?["aType"] == 300 && (int?)row?["aID"] == pool)!;
        var open = $"AcquireMailItem?mailNo={box["no"]}&chosenType=0&pickItemID=-1&cKey=sl-open-{pool}";
        var opened = await Send(client, token, key, open);
        Assert.True(JsonNode.DeepEquals(opened, await Send(client, token, key, open)));
        var reward = opened["sendMailItem"]!;
        Assert.Contains(content.Draws[pool], row => row.Type == (int)reward["type"]! &&
            row.Value == (int)reward["value"]! && row.Quantity == (int)reward["qty"]!);
        var gift = Assert.Single((await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray(),
            row => (int?)row?["sType"] == 35 && (int?)row?["aID"] == (int)reward["value"]!)!;
        var claim = $"AcquireMailItem?mailNo={gift["no"]}&chosenType=0&pickItemID=-1&cKey=sl-claim-{pool}";
        var claimed = await Send(client, token, key, claim);
        Assert.True(JsonNode.DeepEquals(claimed, await Send(client, token, key, claim)));
    }

    private static string ShadowlandTeam(int hero) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes($"{hero},0,0")));
}
