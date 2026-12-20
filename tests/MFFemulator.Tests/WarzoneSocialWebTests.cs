using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Warzone;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task WarzonePracticeReadsSavedRostersFromCurrentFriendsAndAllianceMembers()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        const string friendsList = "GetWarZoneFriendOpponentList?";
        const string allianceList = "GetWarZoneAllianceOpponentList?";
        try
        {
            GameSession viewer, friend, ally;
            string[] playerDeck, friendDeck, allyDeck;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var stores = server.Services.GetRequiredService<IGameMasterStore>();
                viewer = await Open(admin, "Otherworld leader");
                friend = await Open(admin, "Otherworld friend");
                ally = await Open(admin, "Otherworld member");
                var pending = await Open(admin, "Otherworld applicant");
                var viewerId = viewer.Binding.AccountId;
                var friendId = friend.Binding.AccountId;
                var allyId = ally.Binding.AccountId;
                var pendingId = pending.Binding.AccountId;
                await stores.ExecuteManagementAsync(viewerId, "warzone-alliance-gold-fixture", (account, _) =>
                {
                    account.Balances.Single(row => row.Resource == "gcoin").Amount = 1_000_000;
                    return new GameMasterMutation<bool>(true, "");
                });
                var name = AllianceText("Otherworld Guild");
                var created = await FriendSend(client, viewer, $"CreateAlliance?country=cn&guildName={name}&cKey=guild");
                var guild = (long)created["guID"]!;
                await FriendSend(client, ally, $"JoinAlliance?guID={guild}&cKey=apply");
                await FriendSend(client, pending, $"JoinAlliance?guID={guild}&cKey=apply");
                await FriendSend(client, viewer, $"DecideAllianceReqJoin?guID={guild}&id=1&targetID={allyId}&decide=1&cKey=accept");
                await FriendSend(client, viewer, $"ReqBuddy?target={friendId}&cKey=invite");
                await FriendSend(client, viewer, $"ReqBuddy?target={pendingId}&cKey=pending");
                await FriendSend(client, friend, $"AcceptBuddy?target={viewerId}&deny=0&cKey=accept");
                Assert.Empty(FriendIds(await FriendSend(client, viewer, friendsList), "buddyList"));
                Assert.Empty(FriendIds(await FriendSend(client, viewer, allianceList), "allianceMemberList"));

                playerDeck = await SaveWarzonePracticeDeck(client, admin, viewer, 0);
                friendDeck = await SaveWarzonePracticeDeck(client, admin, friend, 1);
                allyDeck = await SaveWarzonePracticeDeck(client, admin, ally, 2);
                await SaveWarzonePracticeDeck(client, admin, pending, 0);
                var player = (await admin.LoadGameAccountAsync(viewer.Binding))!;
                var savedFriend = (await admin.LoadGameAccountAsync(friend.Binding))!;
                var savedAlly = (await admin.LoadGameAccountAsync(ally.Binding))!;
                Assert.Equal(new[] { friendId }, FriendIds(await FriendSend(client, viewer, friendsList), "buddyList"));
                var alliance = await FriendSend(client, viewer, allianceList);
                Assert.Equal(new[] { allyId }, FriendIds(alliance, "allianceMemberList"));
                Assert.Equal(PlayerProfile.EncodeNickname("Otherworld Guild"), (string?)alliance["allianceMemberList"]![0]!["alliance"]);

                var detail = (await FriendSend(client, viewer, $"GetWarZoneOpponentInfo?opponentUID={friendId}"))["opponentInfo"]!;
                Assert.Equal(friendId, (long)detail["uID"]!);
                var actualHero = Assert.Single(detail["heroList"]!.AsArray())!;
                var group = WarzoneDeckSlot.Parse(friendDeck[0])!.HeroGroup;
                var savedHero = Assert.Single(savedFriend.Characters, row => (int?)JsonNode.Parse(row.DetailsJson)?["gid"] == group);
                Assert.Equal(group, (int)actualHero["gid"]!);
                Assert.Equal(savedHero.CharacterId, (long)actualHero["id"]!);
                Assert.Equal(savedHero.Level, (int)actualHero["lv"]!);

                foreach (var (opponentId, deck) in new[] { (friendId, friendDeck), (allyId, allyDeck) })
                {
                    var match = await FriendSend(client, viewer, $"GetWarZoneFriendlyMatchInfo?opponentUID={opponentId}&seasonID=24");
                    AssertWarzonePracticeRoster(match["playerData"]!, viewerId, playerDeck);
                    AssertWarzonePracticeRoster(match["opponentData"]!, opponentId, deck);
                }
                foreach (var before in new[] { player, savedFriend, savedAlly })
                {
                    var session = new[] { viewer, friend, ally }.Single(row => row.Binding.AccountId == before.Id);
                    var after = (await admin.LoadGameAccountAsync(session.Binding))!;
                    Assert.True(JsonNode.DeepEquals(WarzoneService.SavedPlayer(before), WarzoneService.SavedPlayer(after)));
                    Assert.Equal(before.Balances.OrderBy(row => row.Resource).Select(row => (row.Resource, row.Amount)),
                        after.Balances.OrderBy(row => row.Resource).Select(row => (row.Resource, row.Amount)));
                    Assert.Equal(before.Items.OrderBy(row => row.InstanceId).Select(row => (row.InstanceId, row.Quantity, row.DetailsJson)),
                        after.Items.OrderBy(row => row.InstanceId).Select(row => (row.InstanceId, row.Quantity, row.DetailsJson)));
                }
            }

            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            var reopened = restarted.Services.GetRequiredService<AccountAdministration>();
            var id = friend.Binding.AccountId;
            var practice = await FriendSend(resumed, viewer, $"GetWarZoneFriendlyMatchInfo?opponentUID={id}&seasonID=24");
            AssertWarzonePracticeRoster(practice["opponentData"]!, id, friendDeck);
            await reopened.ResetAsync(id);
            await reopened.SelectAsync(id);
            var newGeneration = await reopened.OpenSelectedGameSessionAsync();
            await SaveWarzonePracticeDeck(resumed, reopened, newGeneration, 1);
            Assert.Empty(FriendIds(await FriendSend(resumed, viewer, friendsList), "buddyList"));
            Assert.Equal(new[] { ally.Binding.AccountId }, FriendIds(await FriendSend(resumed, viewer, allianceList), "allianceMemberList"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static async Task<string[]> SaveWarzonePracticeDeck(HttpClient client, AccountAdministration admin, GameSession session, int heroIndex)
    {
        var account = (await admin.LoadGameAccountAsync(session.Binding))!;
        var group = account.Characters.Select(row => (int)JsonNode.Parse(row.DetailsJson)!["gid"]!).Order().ElementAt(heroIndex);
        var deck = new[] { new WarzoneDeckSlot(group, 0, 1, 0).Save(), new WarzoneDeckSlot(0, 1, 0, 0).Save() };
        await FriendSend(client, session, $"SaveWarZoneDeck?deckInfo={AllianceText(string.Join(',', deck))}&teamBuffPreset=1&cKey=deck");
        return deck;
    }

    private static void AssertWarzonePracticeRoster(JsonNode roster, long id, string[] deck)
    {
        Assert.Equal(id, (long)roster["uID"]!);
        Assert.Equal(deck, roster["wzDeck"]!.AsArray().Select(row => (string)row!));
        Assert.Equal(WarzoneDeckSlot.Parse(deck[0])!.HeroGroup, (int)Assert.Single(roster["hList"]!.AsArray())!["gid"]!);
    }
}
