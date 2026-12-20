using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task HeroStrengthOrdersRealLocalPlayersAndAddsThreeHundredPerLearnedSkillLevel()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory);
            using var client = server.CreateClient();
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            var first = await Open(admin, "First hero strength account");
            var second = await Open(admin, "Second hero strength account");
            var roster = (await admin.LoadGameAccountAsync(first.Binding))!.Characters;
            var hero = roster.First(row => JsonNode.Parse(row.DetailsJson)?["skill"] is JsonArray { Count: > 0 });
            var group = (int)JsonNode.Parse(hero.DetailsJson)!["gid"]!;
            var query = $"ViewEnhancedHeroRank?hgi={group}&hi={hero.CharacterId}&wi=1&pg=1";
            var before = await FriendSend(client, first, query);
            Assert.Equal(new[] { first.Binding.AccountId, second.Binding.AccountId }, FriendIds(before, "tr"));
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(second.Binding.AccountId,
                "hero-rank-single-skill-fixture", (account, _) =>
                {
                    var target = account.Characters.Single(entry => entry.CharacterId == hero.CharacterId);
                    var state = JsonNode.Parse(target.DetailsJson)!.AsObject();
                    state["skill"]![0] = (int)state["skill"]![0]! + 1;
                    target.DetailsJson = state.ToJsonString();
                    return new GameMasterMutation<bool>(true, "");
                });
            var after = await FriendSend(client, second, query);
            Assert.Equal((long)before["scr"]! + 300, (long)after["scr"]!);
            Assert.Equal(new[] { second.Binding.AccountId, first.Binding.AccountId }, FriendIds(after, "tr"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task PaidDimensionVictoryPersistsShieldExperienceAndArchiveAcrossRetryAndRestart()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            long id;
            JsonObject victory;
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var session = await Open(admin, "Natural XP transaction fixture");
                id = session.Binding.AccountId;
                var before = (await admin.LoadGameAccountAsync(session.Binding))!.Balances.Single(row => row.Resource == "ge").Amount;
                var start = await FriendSend(client, session, "StartStages?stageID=450115&useEnergy=1&cKey=shield-win");
                var spent = before - (long)start["ugi"]!["ge"]!;
                Assert.True(spent > 0);
                var finish = $"FinishStages?stageID=450115&gameKey={start["gameKey"]}&finished=1&rank=3&clearTime=75";
                victory = await FriendSend(client, session, finish);
                Assert.Equal(spent * 10, (int)victory["addShieldExp"]!);
                Assert.NotEmpty(victory["collectionReward"]!.AsArray());
                Assert.True(JsonNode.DeepEquals(victory, await FriendSend(client, session, finish)));

                var lost = await FriendSend(client, session, "StartStages?stageID=450115&useEnergy=1&cKey=shield-loss");
                var loss = await FriendSend(client, session, $"FinishStages?stageID=450115&gameKey={lost["gameKey"]}&finished=0&rank=0");
                Assert.Null(loss["addShieldExp"]);
                Assert.Null(loss["collectionReward"]);
            }

            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            var restored = await restarted.Services.GetRequiredService<AccountAdministration>().OpenSelectedGameSessionAsync();
            Assert.Equal(id, restored.Binding.AccountId);
            var profile = await FriendSend(resumed, restored, "GetAchievementList?");
            Assert.Equal((int)victory["sLv"]!, (int)profile["shieldLevel"]!);
            Assert.Equal((int)victory["sExp"]!, (int)profile["shieldExp"]!);
            var collection = await FriendSend(resumed, restored, "GetCollectionInfo?");
            Assert.Equal((int)Assert.Single(victory["rCList"]!.AsArray())!["cID"]!,
                (int)Assert.Single(collection["collectionInfo"]!["cList"]!.AsArray())!["cID"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
