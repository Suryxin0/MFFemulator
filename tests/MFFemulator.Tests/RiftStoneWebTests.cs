using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task RiftContinuousPlaySpendsAConfiguredTicketFromTheSecondStartAndProjectsBalanceOnFinish()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, _ => 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "rift-auto-test",
                (account, _) =>
                {
                    var progress = account.Progress.Single(row => row.Name == "stagePlayInfo");
                    var stages = JsonNode.Parse(progress.ValueJson)!;
                    stages["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 540305, ["cc"] = 1, ["br"] = 3 });
                    progress.ValueJson = stages.ToJsonString();
                    account.Balances.Single(row => row.Resource == "ge").Amount = 100;
                    account.Progress.Add(new AccountProgress
                    {
                        Name = PlayerProfile.NicknameFragment, ValueJson = "\"裂缝测试\"",
                    });
                    return new GameMasterMutation<bool>(true, "");
                });
            var gm = server.Services.GetRequiredService<GameMasterService>();
            var ticket = Assert.Single((await gm.ReadAccountAsync(1))!.Items, row => row.ItemType == 301);
            var free = await Send(client, token, key, "OpenStoryHidden?grade=1&cKey=rift-auto-room");
            var dungeon = free["storyHiddenInfo"]!;
            Assert.Equal(PlayerProfile.EncodeNickname("裂缝测试"), (string?)dungeon["hostInfo"]!["nick"]);
            var hash = (string)dungeon["hdHash"]!;
            var stage = 610001 + (int)dungeon["hdID"]! / 100 * 100;
            var rules = server.Services.GetRequiredService<WarContent>().Stages[stage];
            var team = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes("3")));

            string Start(string stamp) => $"StartStoryHidden?hdHash={hash}&stageID={stage}&heroes={team}&cKey={stamp}";
            string Finish(JsonObject started, bool clear) =>
                $"FinishStoryHidden?hdHash={hash}&stageID={stage}&gameKey={started["gameKey"]}&finished={(clear ? 1 : 0)}";
            var manual = await Send(client, token, key, Start("rift-manual"));
            var manualFinish = await Send(client, token, key, Finish(manual, true));
            Assert.False(manualFinish.ContainsKey("clearTicketsLeft"));

            var first = await Send(client, token, key,
                Start("rift-auto-one") + $"&autoRunClearTicketISN={ticket.InstanceId}&autoRunCount=1");
            var firstFinish = await Send(client, token, key, Finish(first, true));
            Assert.Equal(ticket.Quantity, (long)firstFinish["clearTicketsLeft"]!);

            var next = Start("rift-auto-two") + $"&autoRunClearTicketISN={ticket.InstanceId}&autoRunCount=2";
            var second = await Send(client, token, key, next);
            Assert.True(JsonNode.DeepEquals(second, await Send(client, token, key, next)));
            var afterStart = (await gm.ReadAccountAsync(1))!;
            Assert.Equal(100 - 3 * rules.EnergyCost, afterStart.Balances["ge"]);
            Assert.Equal(ticket.Quantity - rules.ClearTickets, Assert.Single(afterStart.Items, row => row.ItemType == 301).Quantity);
            var failure = await Send(client, token, key, Finish(second, false));
            Assert.Equal(ticket.Quantity - rules.ClearTickets, (long)failure["clearTicketsLeft"]!);
            Assert.Equal((int)firstFinish["storyHiddenInfo"]!["hdPoint"]!, (int)failure["storyHiddenInfo"]!["hdPoint"]!);
            Assert.True(JsonNode.DeepEquals(failure, await Send(client, token, key, Finish(second, false))));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RiftFirstClearStonesUnlockAPaidRoomOnTheNextGameDay()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, _ => 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "rift-entry-test",
                (account, _) =>
                {
                    var progress = account.Progress.Single(row => row.Name == "stagePlayInfo");
                    var stages = JsonNode.Parse(progress.ValueJson)!;
                    stages["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 540305, ["cc"] = 1, ["br"] = 3 });
                    progress.ValueJson = stages.ToJsonString();
                    account.Balances.Single(row => row.Resource == "ge").Amount = 100;
                    account.Balances.Single(row => row.Resource == "gcoin").Amount = 100_000;
                    return new GameMasterMutation<bool>(true, "");
                });
            var gm = server.Services.GetRequiredService<GameMasterService>();
            Assert.DoesNotContain((await gm.ReadAccountAsync(1))!.Items, item => item.ItemId is >= 9601 and <= 9606);

            var free = await Send(client, token, key, "OpenStoryHidden?grade=1&cKey=rift-free-room");
            var dungeon = free["storyHiddenInfo"]!;
            var hash = (string)dungeon["hdHash"]!;
            var stageBase = 610000 + (int)dungeon["hdID"]! / 100 * 100;
            var team = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes("3")));
            var earned = 0;
            for (var step = 1; step <= 3; step++)
            {
                var stage = stageBase + step;
                var start = await Send(client, token, key,
                    $"StartStoryHidden?hdHash={hash}&stageID={stage}&heroes={team}&cKey=rift-first-{step}");
                var result = await Send(client, token, key,
                    $"FinishStoryHidden?hdHash={hash}&stageID={stage}&gameKey={start["gameKey"]}&finished=1");
                var firstClear = Assert.Single(result["firstRewardList"]!.AsArray(), row => (int?)row?["value"] == 9601);
                earned += (int)firstClear!["qty"]!;
            }
            Assert.Equal(60, earned);
            var stock = Assert.Single((await gm.ReadAccountAsync(1))!.Items, item => item.ItemId == 9601);
            Assert.True(stock.Quantity >= earned);

            var material = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes($"{stock.InstanceId}:50")));
            await Send(client, token, key,
                $"AutoComposeRankupItem?targetItemID=9602&targetCount=25&materials={material}&cKey=rift-earn-paid");
            clock.Now = clock.Now.AddDays(1);
            var paid = await Send(client, token, key, "OpenStoryHidden?grade=2&cKey=rift-earned-room");
            Assert.Equal(2, (int)paid["storyHiddenInfo"]!["hdID"]! % 100);
            Assert.NotEqual(hash, (string?)paid["storyHiddenInfo"]!["hdHash"]);
            Assert.DoesNotContain((await gm.ReadAccountAsync(1))!.Items, item => item.ItemId == 9602);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RiftHigherGradesCanBeComposedOpenedAndPlayedUsingOrdinaryStones()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, _ => 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "rift-high-grade-test", (account, _) =>
            {
                var progress = account.Progress.Single(row => row.Name == "stagePlayInfo");
                var stages = JsonNode.Parse(progress.ValueJson)!;
                stages["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 540305, ["cc"] = 1, ["br"] = 3 });
                progress.ValueJson = stages.ToJsonString();
                account.Balances.Single(row => row.Resource == "gcoin").Amount = 5_000_000;
                account.Balances.Single(row => row.Resource == "ge").Amount = 300;
                InventoryChanges.Add(account, 9601, 131, 999, 1500);
                return new GameMasterMutation<bool>(true, "");
            });

            var gm = server.Services.GetRequiredService<GameMasterService>();
            for (var grade = 3; grade <= 6; grade++)
            {
                var item = 9600 + grade;
                var remaining = 25L << (grade - 1);
                var materials = new List<string>();
                var stocks = (await gm.ReadAccountAsync(1))!.Items.Where(row => row.ItemId == 9601).OrderBy(row => row.InstanceId);
                foreach (var stock in stocks)
                {
                    var take = Math.Min(remaining, stock.Quantity);
                    materials.Add($"{stock.InstanceId}:{take}");
                    remaining -= take;
                    if (remaining == 0) break;
                }
                Assert.Equal(0, remaining);
                var encoded = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(string.Join(',', materials))));
                var composed = await Send(client, token, key,
                    $"AutoComposeRankupItem?targetItemID={item}&targetCount=25&materials={encoded}&cKey=rift-compose-grade-{grade}");
                Assert.Contains(composed["attachedItemList"]!.AsArray(),
                    row => (int?)row?["value"] == item && (int?)row?["qty"] == 25);

                var open = $"OpenStoryHidden?grade={grade}&cKey=rift-open-grade-{grade}";
                var opened = await Send(client, token, key, open);
                Assert.True(JsonNode.DeepEquals(opened, await Send(client, token, key, open)));
                var room = opened["storyHiddenInfo"]!;
                var dungeon = (int)room["hdID"]!;
                Assert.Equal(grade, dungeon % 100);
                Assert.DoesNotContain((await gm.ReadAccountAsync(1))!.Items, row => row.ItemId == item);

                var stage = 610001 + dungeon / 100 * 100;
                var team = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes("3")));
                var started = await Send(client, token, key,
                    $"StartStoryHidden?hdHash={room["hdHash"]}&stageID={stage}&heroes={team}&cKey=rift-start-grade-{grade}");
                var battle = await Send(client, token, key,
                    $"FinishStoryHidden?hdHash={room["hdHash"]}&stageID={stage}&gameKey={started["gameKey"]}&finished=1");
                Assert.Equal(1, (int)battle["storyHiddenInfo"]!["myInfo"]!["clearCnt"]!);
                Assert.Equal(1, (int)Assert.Single(battle["collectionReward"]!.AsArray())!["qty"]!);
                clock.Now = clock.Now.AddDays(1);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RiftStoneRecipesFeedRoomOpeningAndReplayWithoutAnotherCharge()
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key, lastCompose;
            JsonObject receipt;
            long otherId;
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                otherId = await server.Services.GetRequiredService<IAccountAdministration>().CreateAsync("Other");
                var store = server.Services.GetRequiredService<IGameMasterStore>();
                await store.ExecuteManagementAsync(1, "rift-stones-test", (account, _) =>
                {
                    account.Balances.Single(row => row.Resource == "gcoin").Amount = 100_000;
                    var progress = account.Progress.Single(row => row.Name == "stagePlayInfo");
                    var stages = JsonNode.Parse(progress.ValueJson)!;
                    stages["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 540305, ["cc"] = 1, ["br"] = 3 });
                    progress.ValueJson = stages.ToJsonString();
                    account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 99020,
                        ItemId = 9601, ItemType = 131, Quantity = 100, DetailsJson = "{}" });
                    return new GameMasterMutation<bool>(true, "");
                });

                const string direct = "T2UpgradeHeroMap?targetItemId=9602&isn=99020&qty=2&cKey=rift-direct";
                var composed = await Send(client, token, key, direct);
                Assert.Equal(98_000, (long)composed["coin"]!);
                Assert.Equal(96, (long)composed["qty"]!);
                var second = Assert.Single(composed["updateItemList"]!.AsArray())!;
                Assert.Equal(9602, (int)second["id"]!);
                Assert.Equal(2, (int)second["qty"]!);
                Assert.True(JsonNode.DeepEquals(composed, await Send(client, token, key, direct)));

                var dismantled = await Send(client, token, key,
                    $"T2DisassembleHeroMap?targetItemId=9602&isn={second["isn"]}&cKey=rift-dismantle");
                Assert.Equal(97_200, (long)dismantled["coin"]!);
                Assert.Equal(1, (long)dismantled["qty"]!);
                Assert.Equal(98, (long)dismantled["updateItemList"]![0]!["qty"]!);

                var third = await Send(client, token, key, Compose(9603, 1, $"99020:2,{second["isn"]}:1", "rift-mixed"));
                Assert.Equal(94_700, (long)third["ugi"]!["gcoin"]!);
                Assert.Equal(9603, (int)third["attachedItemList"]![0]!["value"]!);
                Assert.Equal(new long[] { 1, 0, 96 }, third["updateItemList"]!.AsArray().Select(row => (long)row!["qty"]!));

                lastCompose = Compose(9602, 25, "99020:50", "rift-open-stones");
                receipt = await Send(client, token, key, lastCompose);
                Assert.Equal(69_700, (long)receipt["ugi"]!["gcoin"]!);
                var room = await Send(client, token, key, "OpenStoryHidden?grade=2&cKey=rift-open");
                Assert.Equal(2, (int)room["storyHiddenInfo"]!["hdID"]! % 100);
                Assert.Equal(0, (long)room["updateItemList"]![0]!["qty"]!);
            }

            await using var restart = new WarServer(directory);
            using var resumed = restart.CreateClient();
            Assert.True(JsonNode.DeepEquals(receipt, await Send(resumed, token, key, lastCompose)));
            var gm = restart.Services.GetRequiredService<GameMasterService>();
            var saved = (await gm.ReadAccountAsync(1))!;
            Assert.Equal(69_700, saved.Balances["gcoin"]);
            Assert.Equal(46, Assert.Single(saved.Items, row => row.ItemId == 9601).Quantity);
            Assert.DoesNotContain(saved.Items, row => row.ItemId == 9602);
            Assert.Single(saved.Items, row => row.ItemId == 9603);
            Assert.DoesNotContain((await gm.ReadAccountAsync(otherId))!.Items, row => row.ItemId is >= 9601 and <= 9606);
            Assert.Single((await Send(resumed, token, key, "GetStoryHiddenList?"))["storyHiddenList"]!.AsArray());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static string Compose(int target, int count, string materials, string request) =>
            $"AutoComposeRankupItem?targetItemID={target}&targetCount={count}&materials=" +
            $"{Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(materials)))}&cKey={request}";
    }

    [Fact]
    public async Task RankMaterialsComposeAndDisassembleAcrossInventoryTypes()
    {
        const int baseItem = 1140001;
        const long baseSerial = 99030;
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var store = server.Services.GetRequiredService<IGameMasterStore>();
            await store.ExecuteManagementAsync(1, "rank-materials-test", (account, _) =>
            {
                account.Balances.Single(row => row.Resource == "gcoin").Amount = 2_000_000;
                account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = baseSerial,
                    ItemId = baseItem, ItemType = 114, Quantity = 200, DetailsJson = """{"lockYN":1}""" });
                return new GameMasterMutation<bool>(true, "");
            });

            var first = await Send(client, token, key,
                $"T2UpgradeHeroMap?targetItemId=1280001&isn={baseSerial}&qty=1&cKey=cube-direct");
            var second = Assert.Single(first["updateItemList"]!.AsArray())!;
            Assert.Equal(128, (int)second["type"]!);
            Assert.Equal(165, (long)first["qty"]!);
            Assert.Equal(1_750_000, (long)first["coin"]!);

            var inputs = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes($"{baseSerial}:35,{second["isn"]}:1")));
            var auto = $"AutoComposeRankupItem?targetItemID=1280002&targetCount=1&materials={inputs}&cKey=cube-auto";
            var third = await Send(client, token, key, auto);
            var result = third["updateItemList"]![0]!;
            Assert.Equal(1280002, (int)result["id"]!);
            Assert.Equal(128, (int)result["type"]!);
            Assert.Equal(new long[] { 1, 0, 130 }, third["updateItemList"]!.AsArray().Select(item => (long)item!["qty"]!));
            Assert.Equal(1_125_000, (long)third["ugi"]!["gcoin"]!);

            var disassemble = $"T2DisassembleHeroMap?targetItemId=1280002&isn={result["isn"]}&cKey=cube-disassemble";
            var dismantled = await Send(client, token, key, disassemble);
            Assert.Equal(0, (long)dismantled["qty"]!);
            Assert.Equal(825_000, (long)dismantled["coin"]!);
            var restored = Assert.Single(dismantled["updateItemList"]!.AsArray())!;
            Assert.Equal(baseSerial, (long)restored["isn"]!);
            Assert.Equal(114, (int)restored["type"]!);
            Assert.Equal(200, (long)restored["qty"]!);
            Assert.Equal(1, (int)restored["lockYN"]!);
            Assert.True(JsonNode.DeepEquals(dismantled, await Send(client, token, key, disassemble)));
            Assert.True(JsonNode.DeepEquals(third, await Send(client, token, key, auto)));

            var login = await Send(client, token, key, "Login?");
            var inventory = login["inventory"]!.AsArray();
            Assert.Equal(825_000, (long)login["ugi"]!["gcoin"]!);
            Assert.DoesNotContain(inventory, item => (int?)item?["id"] is 1280001 or 1280002);
            Assert.True(JsonNode.DeepEquals(restored, Assert.Single(inventory, item => (long?)item?["isn"] == baseSerial)));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
