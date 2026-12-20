using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    private sealed class BattleClock(int hour) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 20, hour, 59, 58, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(14, false)]
    public async Task HiddenRoomStartBeforeExpiryDistinguishesSameDayFromExpiredDay(int hour, bool sameDay)
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(hour);
        try
        {
            await using var server = new WarServer(directory, _ => 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            var session = (await admin.ResolveSessionAsync(token))!;
            var hidden = server.Services.GetRequiredService<HiddenStoryService>();
            await admin.ExecuteAsync(session, (account, _) =>
            {
                var progress = account.Progress.Single(row => row.Name == "stagePlayInfo");
                var value = JsonNode.Parse(progress.ValueJson)!;
                foreach (var id in new[] { 540305, 490803 })
                    value["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = id, ["cc"] = 1, ["br"] = 3 });
                progress.ValueJson = value.ToJsonString();
                return new JsonObject();
            });
            var room = (await Send(client, token, key, "OpenStoryHidden?grade=1&cKey=open"))["storyHiddenInfo"]!;
            var stage = 610001 + (int)room["hdID"]! / 100 * 100;
            var hash = (string)room["hdHash"]!;
            var cost = server.Services.GetRequiredService<WarContent>().Stages[stage].EnergyCost;
            Task SetEnergy(int energy) => admin.ExecuteAsync(session, (a, _) =>
            {
                CurrencyChanges.Add(a, "ge", energy - a.Balances.Single(x => x.Resource == "ge").Amount);
                return new JsonObject();
            });
            Task<JsonObject?> Start(string stamp) => hidden.StartAsync(session, hash, stage, [3], stamp,
                (_, result, _) => new JsonObject { ["gameKey"] = result.GameKey }, default);
            await SetEnergy(cost - 1);
            Assert.Null(await Start("short"));
            await SetEnergy(cost);
            var start = (await Start("one"))!;
            Assert.True(JsonNode.DeepEquals(start, await Start("one")));
            Assert.Equal(0, (await admin.ReadGameMasterStateAsync(1))!.Balances["ge"]);
            Task<JsonObject?> Finish() => hidden.FinishAsync(session, hash, stage, start["gameKey"]!.ToString(), true,
                (_, result, _) => result.Room, default);
            clock.Now = DateTimeOffset.FromUnixTimeSeconds((long)room["hdEndTime"]!);
            Assert.Empty((await Send(client, token, key, "GetStoryHiddenList?"))["storyHiddenList"]!.AsArray());
            Assert.Null(await Start("expired"));
            var finish = await Finish();
            Assert.Equal(sameDay, finish is not null);
            Assert.True(JsonNode.DeepEquals(finish, await Finish()));
            if (sameDay) clock.Now = clock.Now.AddDays(1);
            var next = await Send(client, token, key, "OpenStoryHidden?grade=1&cKey=another");
            Assert.NotEqual(hash, (string?)next["storyHiddenInfo"]!["hdHash"]);
            Assert.True(JsonNode.DeepEquals(finish, await Finish()));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LastDailySlotWithTwoStartsAndLateFinishGrantsOnlyOnce()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(14);
        try
        {
            await using var server = new WarServer(directory, _ => 0, clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            var session = (await admin.ResolveSessionAsync(token))!;
            var battle = server.Services.GetRequiredService<WarBattleService>();
            var stage = server.Services.GetRequiredService<WarContent>().Stages[340701];
            await admin.ExecuteAsync(session, (account, _) =>
            {
                account.Balances.Single(row => row.Resource == "ge").Amount = 1000;
                var entry = account.Progress.Single(row => row.Name == "stagePlayInfo");
                var value = JsonNode.Parse(entry.ValueJson)!;
                value["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = stage.Id, ["cc"] = 1, ["br"] = 3 });
                entry.ValueJson = value.ToJsonString();
                return new JsonObject();
            });
            var ticket = (await admin.ReadGameMasterStateAsync(1))!.Items.Single(x => x.ItemId == 2001);
            var sweep = $"UseItem?stageID={stage.Id}&itemType=301&isn={ticket.InstanceId}&ticketCount={stage.DailyPlayLimit - 1}&cKey=near-limit";
            var first = await Send(client, token, key, sweep);
            Assert.Equal(stage.DailyPlayLimit - 1, (int)first["todayStagePlayCount"]!);
            var other = await admin.OpenSelectedSessionAsync();
            Task<JsonObject?> Start(AccountSession binding, string stamp) => battle.StartAsync(binding,
                new(stage.Id, true, stamp), (_, result, _) => new JsonObject { ["gameKey"] = result.GameKey }, default);
            await admin.ExecuteAsync(session, (a, _) =>
            {
                CurrencyChanges.Add(a, "ge", stage.EnergyCost - a.Balances.Single(x => x.Resource == "ge").Amount);
                // Isolate the stale-balance case at full price, without a boost.
                CurrencyChanges.Add(a, "gbp", -a.Balances.Single(x => x.Resource == "gbp").Amount);
                return new JsonObject();
            });
            var one = (await Start(session, "a"))!;
            Assert.True(JsonNode.DeepEquals(one, await Start(other, "a")));
            var two = (await Start(other, "b"))!;
            Assert.False(JsonNode.DeepEquals(one, two));
            // Preserve the user's explicit decision on stale balances in manual play.
            Assert.Equal(-stage.EnergyCost, (await admin.ReadGameMasterStateAsync(1))!.Balances["ge"]);
            Task<JsonObject?> Finish(JsonObject started) => battle.FinishAsync(session,
                new(stage.Id, started["gameKey"]!.ToString(), true, 3, 10, 3, 100),
                (_, result, _) => new JsonObject { ["count"] = result.TodayPlays, ["rewards"] = result.Rewards.Count }, default);
            var win = (await Finish(one))!;
            Assert.Equal(stage.DailyPlayLimit, (int)win["count"]!);
            var late = (await Finish(two))!;
            Assert.Equal(stage.DailyPlayLimit, (int)late["count"]!);
            Assert.Equal(0, (int)late["rewards"]!);
            Assert.Null(await Start(session, "c"));
            clock.Now = clock.Now.AddSeconds(3);
            Assert.True(JsonNode.DeepEquals(late, await Finish(two)));
            Assert.True(JsonNode.DeepEquals(first, await Send(client, token, key, sweep)));
            Assert.NotNull(await Start(session, "c"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
