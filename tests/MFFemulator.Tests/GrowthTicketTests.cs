using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task GrowthTicketsUpdateAllCurrentFormsAndKeepGroupAssignmentsAcrossRestart()
    {
        var directory = TemporaryDirectory();
        try
        {
            string token, key;
            long gold;
            var receipts = new Dictionary<string, JsonObject>();
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var gm = server.Services.GetRequiredService<GameMasterService>();
                await gm.AdjustItemAsync(1, 1000013, 5);
                var map = (await gm.ReadAccountAsync(1))!.Items.Single(x => x.ItemId == 1000013);
                await Send(client, token, key, $"UseItem?itemType=100&isn={map.InstanceId}&heroGroupID=13&cKey=summon");
                await Send(client, token, key, "ChangeDeck?heroID=1001301,1061000126,1041000726,1091000326,1001301,0,0,0,0,0,0,0,0,0,0&curDeck=1&startIdx=0,0,0,0,0&cKey=two");
                await Send(client, token, key, "SetRepHero?hi=1001301&cKey=rep");
                await Send(client, token, key, "EquipStrikerSlot?targetHeroGroupID=3&strikerHeroGroupID=13&equipType=1&cKey=striker");
                await Send(client, token, key, "DispatchHeroes?chapter=1&dispatchList=1:13&cKey=assign");
                gold = (await gm.ReadAccountAsync(1))!.Balances["gcoin"];
                foreach (var (id, type, level) in new[] { (2501, 308, 2), (2601, 309, 1), (2704, 310, 6), (2805, 311, 6) })
                {
                    await gm.AdjustItemAsync(1, id, 1);
                    var item = (await gm.ReadAccountAsync(1))!.Items.Single(i => i.ItemId == id);
                    var query = $"UseItem?itemType={type}&isn={item.InstanceId}&heroGroupID=13&cKey=ticket-{id}";
                    var reply = await Send(client, token, key, query);
                    receipts.Add(query, reply);
                    Assert.Equal(0, (int)reply["qty"]!);
                    if (type is 308 or 310)
                    {
                        Assert.Equal(level, (int)reply["grade"]!);
                        Assert.Equal(1001300 + level, (long)reply["repHeroId"]!);
                        Assert.Equal(item.InstanceId, (long)reply["updateItems"]![0]!["isn"]!);
                    }
                    else Assert.Equal(level, (int)reply["aLv"]!);
                    Assert.True(JsonNode.DeepEquals(reply, await Send(client, token, key, query)));
                }
            }
            await using var restarted = new WarServer(directory);
            using var second = restarted.CreateClient();
            foreach (var (query, reply) in receipts)
                Assert.True(JsonNode.DeepEquals(reply, await Send(second, token, key, query)));
            var login = await Send(second, token, key, "Login?");
            Assert.Equal(gold, (long)login["ugi"]!["gcoin"]!);
            Assert.Equal(1001306, (long)login["accountInfo"]!["repHeroId"]!);
            var deck = login["accountInfo"]!["heroID"]!.AsArray();
            Assert.Equal(2, deck.Count(row => (long?)row == 1001306));
            Assert.DoesNotContain(deck, row => (long?)row == 1001301);
            var heroes = login["heroList"]!.AsArray();
            Assert.Equal(6, (int)heroes.Single(h => (long?)h?["id"] == 1001306)!["aLv"]!);
            Assert.Equal(13, (int)heroes.Single(h => (int?)h?["gid"] == 3)!["strikerSlot"]!);
            Assert.Equal(13, (int)login["dispatchChapterList"]![0]!["dispatchHeroList"]![0]!["heroGroupId"]!);
            Assert.DoesNotContain(login["inventory"]!.AsArray(), i => (int?)i?["id"] is 2501 or 2601 or 2704 or 2805);
            await Play(second, token, key, 540101, "with-new-identity");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task MasteryTicketDoesNotAddServerGradeGateAndWrongTypeDoesNotConsume()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            await admin.CreateAsync("Synthetic ticket");
            var session = await admin.OpenSelectedSessionAsync();
            var template = server.Services.GetRequiredService<HeroGrowthContent>().Summons[13].Hero;
            await admin.ExecuteAsync(session, (a, _) =>
            {
                a.Characters.Add(new AccountCharacter { AccountId = a.Id, CharacterId = (long)template["id"]!,
                    Level = 1, Experience = 0, DetailsJson = template.ToJsonString() });
                return new JsonObject();
            });
            var gm = server.Services.GetRequiredService<GameMasterService>();
            await gm.AdjustItemAsync(1, 2805, 1);
            var ticket = (await gm.ReadAccountAsync(1))!.Items.Single(i => i.ItemId == 2805);
            var growth = server.Services.GetRequiredService<HeroGrowthService>();
            Assert.Null(await growth.UseTicketAsync(session, 310, ticket.InstanceId, 13, "wrong-type", default));
            Assert.Null(await growth.UseTicketAsync(session, 311, ticket.InstanceId, 28, "missing", default));
            var result = await growth.UseTicketAsync(session, 311, ticket.InstanceId, 13, "artificial", default);
            Assert.Equal(6, (int)result!.Hero["aLv"]!);
            Assert.Equal(1, (int)result.Hero["grade"]!);
            Assert.Equal(0, result.Items.Single().Quantity);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
