using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task TeamBattleArenaAutoRunChargesOnlyLaterGamesAndReplaysCurrentTicketBalance()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        var deck = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes("3,1,7-0,0,0-0,0,0-0,0,0-0,0,0")));
        try
        {
            GameSession viewer, peer;
            long ticketSerial;
            string firstFinish, secondStart, secondFinish;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                viewer = await Open(admin, "Arena automatic runner");
                peer = await Open(admin, "Arena real opponent");
                var gm = server.Services.GetRequiredService<IGameMasterStore>();
                ticketSerial = await gm.ExecuteManagementAsync(viewer.Binding.AccountId, "arena-auto-ticket-fixture", (account, _) =>
                {
                    var ticket = account.Items.Single(row => row.ItemType == 301);
                    ticket.Quantity = 6;
                    return new GameMasterMutation<long>(ticket.InstanceId, "");
                });

                foreach (var session in new[] { viewer, peer })
                    await FriendSend(client, session, $"SaveTeamBattleArenaDeck?deck={deck}&cKey=arena-auto-deck");
                await Match(client, viewer, 1);
                var first = Start(peer, 1, ticketSerial);
                var opened = await FriendSend(client, viewer, first);
                Assert.Equal(1, (int)opened["autoRunCount"]!);
                Assert.Equal(peer.Binding.AccountId, (long)opened["opponentData"]!["uID"]!);
                Assert.True(JsonNode.DeepEquals(opened, await FriendSend(client, viewer, first)));
                Assert.Equal(6L, await Tickets(admin, viewer));

                firstFinish = Finish((long)opened["gameKey"]!, true);
                var won = await FriendSend(client, viewer, firstFinish);
                Assert.Equal(6, (int)won["clearTicketsLeft"]!);
                Assert.Equal(100, (int)Assert.Single(won["attachedItemList"]!.AsArray())!["qty"]!);

                await Match(client, viewer, 2);
                var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var db = await factory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("""
                        CREATE TRIGGER team_arena_auto_start_failure BEFORE INSERT ON HeroGrowthReceipts
                        BEGIN SELECT RAISE(ABORT, 'fixture'); END
                        """);

                secondStart = Start(peer, 2, ticketSerial);
                await AssertTimelineRejected(client, viewer, secondStart);
                Assert.Equal(6L, await Tickets(admin, viewer));
                await using (var db = await factory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER team_arena_auto_start_failure");

                var paid = await FriendSend(client, viewer, secondStart);
                Assert.Equal(2, (int)paid["autoRunCount"]!);
                Assert.Equal(3L, await Tickets(admin, viewer));
                Assert.True(JsonNode.DeepEquals(paid, await FriendSend(client, viewer, secondStart)));
                Assert.Equal((long)paid["gameKey"]!, (long)(await FriendSend(client, viewer, secondStart + "-retry"))["gameKey"]!);
                Assert.Equal(3L, await Tickets(admin, viewer));
                secondFinish = Finish((long)paid["gameKey"]!, false);
                await AssertTimelineRejected(client, peer, secondFinish);
            }

            clock.Now = clock.Now.AddDays(1);
            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            var accounts = restarted.Services.GetRequiredService<AccountAdministration>();
            Assert.Equal(2, (int)(await FriendSend(resumed, viewer, secondStart))["autoRunCount"]!);
            var lost = await FriendSend(resumed, viewer, secondFinish);
            Assert.Equal(2, (int)lost["gameResult"]!);
            Assert.Equal(3, (int)lost["clearTicketsLeft"]!);
            Assert.Equal(1, (int)lost["teamBattleArenaInfo"]!["todayPlayCount"]!);
            Assert.Equal(50, (int)Assert.Single(lost["attachedItemList"]!.AsArray())!["qty"]!);
            Assert.True(JsonNode.DeepEquals(lost, await FriendSend(resumed, viewer, secondFinish + "-retry")));

            await Match(resumed, viewer, 3);
            var third = await FriendSend(resumed, viewer, Start(peer, 3, ticketSerial));
            var cleared = await FriendSend(resumed, viewer, Finish((long)third["gameKey"]!, true));
            Assert.Equal(0, (int)cleared["clearTicketsLeft"]!);
            Assert.Equal(0L, await Tickets(accounts, viewer));
            Assert.Equal(0, (int)(await FriendSend(resumed, viewer, firstFinish))["clearTicketsLeft"]!);

            var ticketRule = restarted.Services.GetRequiredService<ItemIndexContent>().Items.Single(row => row.ItemId == 2001);
            await restarted.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(
                viewer.Binding.AccountId, "arena-auto-refill-fixture", (account, _) =>
                {
                    var refill = Assert.Single(InventoryChanges.Add(account, ticketRule.ItemId, ticketRule.ItemType, ticketRule.MaxStack, 4));
                    Assert.NotEqual(ticketSerial, refill.InstanceId);
                    return new GameMasterMutation<bool>(true, "");
                });
            var late = await FriendSend(resumed, viewer, firstFinish);
            Assert.Equal(4, (int)late["clearTicketsLeft"]!);
            Assert.Equal(250, (int)Assert.Single(late["updateItemList"]!.AsArray())!["qty"]!);
            Assert.Equal(200L, await Tickets(accounts, peer));
            var ownHistory = await FriendSend(resumed, viewer, "GetTeamBattleArenaHistory?");
            var defense = await FriendSend(resumed, peer, "GetTeamBattleArenaHistory?");
            Assert.Equal(3, ownHistory["myHistory"]!.AsArray().Count);
            Assert.Equal(3, defense["opponentHistory"]!.AsArray().Count);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static string Start(GameSession opponent, int attempt, long ticket) =>
            $"StartTeamBattleArena?opponentUID={opponent.Binding.AccountId}&autoRunCount={attempt}&autoRunClearTicketISN={ticket}&cKey=arena-auto-start-{attempt}";

        static string Finish(long battle, bool won) =>
            $"FinishTeamBattleArena?gameKey={battle}&finishType={(won ? 1 : 2)}&clearTime=80&roundResult={(won ? 28 : 0)}&cKey=arena-auto-finish-{battle}";

        static Task<JsonObject> Match(HttpClient client, GameSession session, int attempt) =>
            FriendSend(client, session, $"MatchingTeamBattleArena?isRematch=0&cKey=arena-auto-match-{attempt}");

        static async Task<long> Tickets(AccountAdministration admin, GameSession session) =>
            (await admin.LoadGameAccountAsync(session.Binding))!.Items.SingleOrDefault(row => row.ItemType == 301)?.Quantity ?? 0;
    }
}
