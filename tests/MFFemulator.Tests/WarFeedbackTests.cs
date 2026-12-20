using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task BurningRecoveryIgnoresLegacyClockAndPreservesRemainderAndOverflow()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, clock: clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var gm = server.Services.GetRequiredService<GameMasterService>();
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "legacy-test",
                (account, _) =>
                {
                    var ugi = account.Progress.Single(x => x.Name == "ugi");
                    var saved = JsonNode.Parse(ugi.ValueJson)!;
                    saved["gbplrt"] = 1;
                    ugi.ValueJson = saved.ToJsonString();
                    account.Balances.Single(x => x.Resource == "gbp").Amount = 0;
                    return new GameMasterMutation<bool>(true, "");
                });
            async Task<long> Points() => (long)(await Send(client, token, key, "Login?"))["ugi"]!["gbp"]!;
            var first = (await Send(client, token, key, "Login?"))["ugi"]!;
            Assert.Equal(0, (int)first["gbp"]!);
            Assert.Equal(clock.Now.ToUnixTimeSeconds(), (long)first["gbplrt"]!);
            clock.Now = clock.Now.AddSeconds(89);
            Assert.Equal(0, await Points());
            clock.Now = clock.Now.AddSeconds(1);
            Assert.Equal(1, await Points());
            clock.Now = clock.Now.AddSeconds(45);
            await gm.AdjustBalanceAsync(1, "gbp", -1);
            clock.Now = clock.Now.AddSeconds(45);
            Assert.Equal(1, await Points());
            clock.Now = clock.Now.AddDays(1);
            Assert.Equal(100, await Points());
            await gm.AdjustItemAsync(1, 9921, 1);
            var item = (await gm.ReadAccountAsync(1))!.Items.Single(x => x.ItemId == 9921);
            var charge = await Send(client, token, key, $"UseItem?itemType=351&isn={item.InstanceId}&cnt=1&cKey=refill");
            Assert.Equal(200, (int)charge["ugi"]!["gbp"]!);
            clock.Now = clock.Now.AddDays(1);
            Assert.Equal(200, await Points());
            await gm.AdjustBalanceAsync(1, "gbp", -101);
            clock.Now = clock.Now.AddSeconds(89);
            Assert.Equal(99, await Points());
            clock.Now = clock.Now.AddSeconds(1);
            Assert.Equal(100, await Points());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task BurningPricesMatchClientAtGradeAndPartialBatchBoundaries()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            var content = server.Services.GetRequiredService<WarContent>();
            var stage = content.Stages[450707];
            var points = new AccountBalance { Resource = "gbp" };
            var account = new Account { Label = "test", TemplateId = "test", Balances = [points] };
            BattleCost Price(long value, int count)
            {
                points.Amount = value;
                return content.Burning.Cost(account, stage, count, 100);
            }
            Assert.Equal(new BattleCost(12, 0), Price(3, 1));
            Assert.Equal(new BattleCost(8, 4), Price(4, 1));
            Assert.Equal(new BattleCost(28, 8), Price(11, 3));
            Assert.Equal(new BattleCost(14, 8), Price(101, 2));
            Assert.Equal(new BattleCost(72, 48), Price(200, 12));
            points.Amount = 100;
            Assert.Equal(new BattleCost(4, 4), content.Burning.Cost(account, content.Stages[540101], 1, 100));
            Assert.Equal(new BattleCost(3, 6), content.Burning.Cost(account, content.Stages[280101], 1, 100));
            Assert.Equal(new BattleCost(12, 0), content.Burning.Cost(account, stage with { Type = 49 }, 1, 100));
            account.Progress.Add(new AccountProgress { Name = "termServiceList",
                ValueJson = """[{"abilityID":11004,"expireTime":101}]""" });
            Assert.Equal(new BattleCost(6, 4), Price(100, 1));
            Assert.Equal(new BattleCost(5, 4), Price(101, 1));
            Assert.Equal(new BattleCost(6, 4), content.Burning.Cost(account, stage, 1, 101));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task NativeDispatchListPersistsMultipleSlotsAndReset()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            // GetDispatchHeroList -> Base64Encode("1:3,2:7").
            const string request = "DispatchHeroes?chapter=1&dispatchList=MTozLDI6Nw%3D%3D&cKey=native";
            var assigned = await Send(client, token, key, request);
            var row = assigned["dispatchChapter"]!;
            Assert.Equal(3, (int)row["dispatchHeroList"]![0]!["heroGroupId"]!);
            Assert.Equal(7, (int)row["dispatchHeroList"]![1]!["heroGroupId"]!);
            Assert.True(JsonNode.DeepEquals(assigned, await Send(client, token, key, request)));
            var login = await Send(client, token, key, "Login?");
            Assert.True(JsonNode.DeepEquals(row, login["dispatchChapterList"]![0]));
            var reset = await Send(client, token, key, "DispatchHeroes?chapter=1&dispatchList=&cKey=reset");
            Assert.Empty(reset["dispatchChapter"]!["dispatchHeroList"]!.AsArray());
            Assert.True(JsonNode.DeepEquals(assigned, await Send(client, token, key, request)));
            Assert.Empty((await Send(client, token, key, "Login?"))["dispatchChapterList"]![0]!["dispatchHeroList"]!.AsArray());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task DimensionSevenUsesBurningForManualAndTenClearsWithoutHiddenTickets()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(2);
        try
        {
            string token, key, request;
            JsonObject result;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var session = (await admin.ResolveSessionAsync(token))!;
                await admin.ExecuteAsync(session, (account, _) =>
                {
                    account.Balances.Single(x => x.Resource == "ge").Amount = 123;
                    account.Balances.Single(x => x.Resource == "gbp").Amount = 100;
                    account.Items.Single(x => x.ItemId == 2001).Quantity = 298;
                    // Isolate the burning-cost regression from level-up energy restoration.
                    var profile = account.Progress.Single(row => row.Name == "accountInfo");
                    var state = JsonNode.Parse(profile.ValueJson)!.AsObject();
                    state["sLv"] = 70;
                    state["sExp"] = 0;
                    profile.ValueJson = state.ToJsonString();
                    return new JsonObject();
                });
                const string start = "StartStages?stageID=450707&useEnergy=1&cKey=burn-start";
                var battle = await Send(client, token, key, start);
                Assert.Equal(115, (int)battle["ugi"]!["ge"]!);
                Assert.Equal(96, (int)battle["ugi"]!["gbp"]!);
                Assert.Equal(clock.Now.ToUnixTimeSeconds(), (long)battle["ugi"]!["gbplrt"]!);
                Assert.True(JsonNode.DeepEquals(battle, await Send(client, token, key, start)));
                var end = $"FinishStages?stageID=450707&gameKey={battle["gameKey"]}&finished=1&rank=3&clearTime=75";
                await Send(client, token, key, end);
                var gm = server.Services.GetRequiredService<GameMasterService>();
                await gm.AdjustBalanceAsync(1, "gbp", 4);
                var ticket = (await gm.ReadAccountAsync(1))!.Items.Single(x => x.ItemId == 2001);
                request = $"UseItem?itemType=301&stageID=450707&ticketCount=10&hiddenTicketISN=0&isn={ticket.InstanceId}&cKey=burn-sweep";
                var service = server.Services.GetRequiredService<WarBattleService>();
                // Fifteen runs need 120 even after discount. Nothing may be consumed.
                Assert.Null(await service.SweepAsync(session, 450707, ticket.InstanceId, 15, 0, "short",
                    (_, _, _) => new JsonObject(), default));
                var unchanged = (await gm.ReadAccountAsync(1))!;
                Assert.Equal(115, unchanged.Balances["ge"]);
                Assert.Equal(100, unchanged.Balances["gbp"]);
                Assert.Equal(298, unchanged.Items.Single(x => x.ItemId == 2001).Quantity);
                result = await Send(client, token, key, request);
                Assert.Equal(35, (int)result["ugi"]!["ge"]!);
                Assert.Equal(60, (int)result["ugi"]!["gbp"]!);
                Assert.Equal(278, (int)result["qty"]!);
                Assert.Equal(10, result["clearTicketRewardList"]!.AsArray().Count);
                Assert.False((bool)result["isUsingHiddenTicket"]!);
                Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, request)));
            }
            clock.Now = clock.Now.AddSeconds(95);
            await using var restart = new WarServer(directory, clock: clock);
            using var second = restart.CreateClient();
            Assert.True(JsonNode.DeepEquals(result, await Send(second, token, key, request)));
            var ugi = (await Send(second, token, key, "Login?"))["ugi"]!;
            Assert.Equal(61, (int)ugi["gbp"]!);
            Assert.Equal(35, (int)ugi["ge"]!);
            Assert.Equal(clock.Now.ToUnixTimeSeconds() - 5, (long)ugi["gbplrt"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
