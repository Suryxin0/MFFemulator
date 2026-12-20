using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Timeline;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task TimelineReadsSavedRosterEquippedItemsAndLeagueStandingsAcrossRestart()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        const long firstHero = 1061000126;
        const long leaderHero = 1041000726;
        const long strikerHero = 1091000326;
        try
        {
            GameSession viewer, opponent, foreign;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var stores = server.Services.GetRequiredService<IGameMasterStore>();
                viewer = await Open(admin, "Timeline viewer");
                opponent = await Open(admin, "Timeline opponent");
                foreign = await Open(admin, "Timeline challenger");
                var timeline = server.Services.GetRequiredService<TimelineContent>();
                await SeedTimeline(stores, opponent, 1, 1170, (account, arena) =>
                {
                    arena["defenseDeckNo"] = 2;
                    arena["defenseStartIdx"] = 1;
                    arena["arenaRank"] = new JsonObject
                    {
                        ["prevLeagueID"] = 2, ["prevArenaPoint"] = 1940, ["prevRank"] = 7, ["prevUserCnt"] = 32,
                    };
                    arena["normalHistory"] = new JsonArray(new JsonObject
                    {
                        ["uID"] = viewer.Binding.AccountId, ["result"] = 1,
                    });
                    var savedProfile = account.Progress.Single(row => row.Name == "accountInfo");
                    var profile = JsonNode.Parse(savedProfile.ValueJson)!.AsObject();
                    profile["heroID"] = new JsonArray(leaderHero, strikerHero, firstHero, firstHero, leaderHero, 0);
                    profile["curDeckNo"] = 1;
                    profile["cardDeck"] = new JsonObject
                    {
                        ["1"] = new JsonArray(81002, 0, 0, 0, 0), ["2"] = new JsonArray(81001, 0, 0, 0, 0),
                    };
                    profile["swordDeck"] = new JsonObject { ["1"] = new JsonArray(82001, 0, 0, 0, 0, 0) };
                    savedProfile.ValueJson = profile.ToJsonString();
                    var cardContents = account.Progress.Single(row => row.Name == "cardContents");
                    var savedCardContents = JsonNode.Parse(cardContents.ValueJson)!.AsObject();
                    savedCardContents[timeline.CardGroup.ToString(System.Globalization.CultureInfo.InvariantCulture)] = 2;
                    cardContents.ValueJson = savedCardContents.ToJsonString();
                    var leader = account.Characters.Single(hero => hero.CharacterId == leaderHero);
                    var details = JsonNode.Parse(leader.DetailsJson)!.AsObject();
                    details["skill"] = new JsonArray(4, 1);
                    details["strikerSlot"] = 3;
                    details["isoDeckList"] = new JsonArray(new JsonObject { ["slots"] = "83001,0,0,0,0,0,0,0" });
                    leader.DetailsJson = details.ToJsonString();
                    AddTimelineItem(account, 81001, 50001, ComicCardService.ItemType, new() { ["quality"] = 7 });
                    AddTimelineItem(account, 81002, 50002, ComicCardService.ItemType, new() { ["quality"] = 5 });
                    AddTimelineItem(account, 82001, 50003, SwordService.ItemType, new() { ["enLv"] = 4 });
                    AddTimelineItem(account, 83001, 50004, 200, new() { ["enLv"] = 2 });
                    AddTimelineItem(account, 83002, 50005, 200, new() { ["enLv"] = 3 });
                });
                await SeedTimeline(stores, foreign, 6, 4100);

                var lobby = await FriendSend(client, viewer, "GetArenaInfo?isArenaReset=0");
                Assert.Equal(5, (int)lobby["arenaInfo"]!["arenaLife"]!);
                Assert.Equal(0, (int)lobby["arenaRank"]!["rank"]!);
                Assert.Equal(1, (int)lobby["arenaRank"]!["userCnt"]!);
                var history = await FriendSend(client, viewer, "GetArenaHistory?");
                Assert.Empty(history["normalHistory"]!.AsArray());

                var id = opponent.Binding.AccountId;
                var summary = await FriendSend(client, viewer, $"GetArenaOpponentInfo?opponentUID={id}&summary=0&leagueID=1");
                var compact = summary["opponentInfo"]!;
                Assert.Equal(leaderHero, (long)compact["leaderHeroID"]!);
                Assert.Equal(1, (int)compact["startIdx"]!);
                Assert.Equal(firstHero, (long)compact["hero1"]!["id"]!);
                Assert.Null(compact["hero2"]!["skill"]);
                Assert.Null(compact["hero3"]);
                Assert.Null(compact["isoData"]);
                Assert.Equal(1, (int)summary["opponentRank"]!["rank"]!);

                var detailed = await FriendSend(client, viewer, $"GetArenaOpponentInfo?opponentUID={id}&summary=1&leagueID=1");
                var full = detailed["opponentInfo"]!;
                Assert.Equal(2, full["hero2"]!["skill"]!.AsArray().Count);
                Assert.Equal(strikerHero, (long)Assert.Single(full["strikerHeroList"]!.AsArray())!["id"]!);
                Assert.Equal(81001, (long)Assert.Single(full["cardData"]!.AsArray())!["isn"]!);
                Assert.Equal(4, (int)Assert.Single(full["swordData"]!.AsArray())!["enchantLv"]!);
                Assert.Equal(83001, (long)Assert.Single(full["isoData"]!.AsArray())!["isn"]!);
                Assert.Null(full["inventory"]);
                Assert.Null(full["ugi"]);

                var league = await FriendSend(client, viewer, "GetArenaRankList?leagueID=1&page=1&prevWeek=0");
                var row = Assert.Single(league["ranklist"]!.AsArray())!;
                Assert.Equal(id, (long)row["uID"]!);
                Assert.Equal(leaderHero, (long)row["leaderHeroID"]!);
                Assert.Equal(leaderHero, (long)row["hID"]!);
                Assert.NotNull(row["llTime"]);
                Assert.Empty((await FriendSend(client, viewer, "GetArenaRankList?leagueID=1&page=2&prevWeek=0"))["ranklist"]!.AsArray());
                var lastWeek = await FriendSend(client, viewer, "GetArenaRankList?leagueID=2&page=1&prevWeek=1");
                var snapshot = Assert.Single(lastWeek["ranklist"]!.AsArray())!;
                Assert.Equal(7, (int)snapshot["rank"]!);
                Assert.Equal(32, (int)snapshot["userCnt"]!);
                Assert.Equal(1940, (int)snapshot["arenaPoint"]!);
                var challengers = await FriendSend(client, viewer, "GetArenaRankList?leagueID=6&page=0&prevWeek=0");
                Assert.Equal(foreign.Binding.AccountId, (long)Assert.Single(challengers["ranklist"]!.AsArray())!["uID"]!);
            }

            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            var saved = await FriendSend(resumed, opponent, "GetArenaHistory?");
            Assert.Equal(viewer.Binding.AccountId, (long)Assert.Single(saved["normalHistory"]!.AsArray())!["uID"]!);
            var reopened = restarted.Services.GetRequiredService<AccountAdministration>();
            var current = await reopened.LoadGameAccountAsync(viewer.Binding);
            Assert.NotNull(current);
            Assert.DoesNotContain(current.Progress, row => row.Name == TimelineState.ProgressField);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task TimelineSocialStandingsUseOnlyAcceptedCurrentFriendshipsAndAllianceMembers()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            GameSession viewer, peer, pending;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var stores = server.Services.GetRequiredService<IGameMasterStore>();
                viewer = await Open(admin, "Timeline leader");
                peer = await Open(admin, "Timeline peer");
                pending = await Open(admin, "Timeline applicant");
                await SeedTimeline(stores, viewer, 1, 1110, (account, _) =>
                    account.Balances.Single(balance => balance.Resource == "gcoin").Amount = 1_000_000);
                await SeedTimeline(stores, peer, 2, 1900);
                await SeedTimeline(stores, pending, 2, 2100);
                var id = viewer.Binding.AccountId;
                var peerId = peer.Binding.AccountId;
                var created = await FriendSend(client, viewer, $"CreateAlliance?country=cn&guildName={AllianceText("Timeline Guild")}&cKey=guild");
                var guild = (long)created["guID"]!;
                await FriendSend(client, peer, $"JoinAlliance?guID={guild}&cKey=apply");
                await FriendSend(client, pending, $"JoinAlliance?guID={guild}&cKey=pending");
                await FriendSend(client, viewer, $"DecideAllianceReqJoin?guID={guild}&id=1&targetID={peerId}&decide=1&cKey=accept");
                await FriendSend(client, viewer, $"ReqBuddy?target={peerId}&cKey=invite");
                await FriendSend(client, viewer, $"ReqBuddy?target={pending.Binding.AccountId}&cKey=pending");
                await FriendSend(client, peer, $"AcceptBuddy?target={id}&deny=0&cKey=accept");
                foreach (var operation in new[] { "GetArenaBuddyRankList?", "GetArenaAllianceRankList?" })
                {
                    var reply = await FriendSend(client, viewer, operation);
                    Assert.Equal(new[] { peerId, id }, FriendIds(reply, "ranklist"));
                    var row = reply["ranklist"]![0]!;
                    Assert.Equal(PlayerProfile.EncodeNickname("Timeline Guild"), (string?)row["gName"]);
                    Assert.Equal((string?)row["gName"], (string?)row["alliance"]);
                }
            }

            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            var reopened = restarted.Services.GetRequiredService<AccountAdministration>();
            var storesAfterRestart = restarted.Services.GetRequiredService<IGameMasterStore>();
            Assert.Equal(new[] { peer.Binding.AccountId, viewer.Binding.AccountId },
                FriendIds(await FriendSend(resumed, viewer, "GetArenaBuddyRankList?"), "ranklist"));
            await reopened.ResetAsync(peer.Binding.AccountId);
            await reopened.SelectAsync(peer.Binding.AccountId);
            var freshPeer = await reopened.OpenSelectedGameSessionAsync();
            await SeedTimeline(storesAfterRestart, freshPeer, 2, 1950);
            Assert.Empty(FriendIds(await FriendSend(resumed, viewer, "GetArenaBuddyRankList?"), "ranklist"));
            Assert.Equal(new[] { viewer.Binding.AccountId },
                FriendIds(await FriendSend(resumed, viewer, "GetArenaAllianceRankList?"), "ranklist"));
            Assert.Equal(new[] { pending.Binding.AccountId, freshPeer.Binding.AccountId },
                FriendIds(await FriendSend(resumed, viewer, "GetArenaRankList?leagueID=2&page=1&prevWeek=0"), "ranklist"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static Task SeedTimeline(IGameMasterStore store, GameSession session, int league, int points,
        Action<Account, JsonObject>? setup = null) =>
        store.ExecuteManagementAsync(session.Binding.AccountId, "timeline-test-fixture", (account, _) =>
        {
            var saved = new JsonObject
            {
                ["arenaInfo"] = new JsonObject { ["leagueID"] = league, ["arenaPoint"] = points, ["weeklyPlayCount"] = 1 },
            };
            setup?.Invoke(account, saved);
            account.Progress.Add(new AccountProgress
            {
                AccountId = account.Id, Name = TimelineState.ProgressField, ValueJson = saved.ToJsonString(),
            });
            return new GameMasterMutation<bool>(true, "");
        });

    private static void AddTimelineItem(Account account, long serial, int id, int type, JsonObject details) =>
        account.Items.Add(new AccountItem
        {
            AccountId = account.Id, InstanceId = serial, ItemId = id, ItemType = type, Quantity = 1, DetailsJson = details.ToJsonString(),
        });
}
