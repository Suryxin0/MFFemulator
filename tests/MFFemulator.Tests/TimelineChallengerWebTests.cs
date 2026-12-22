using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Timeline;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task TimelineChallengerReadsStoredHistoryShopAndInventoryWithoutUpdatingAccounts()
    {
        var directory = TemporaryDirectory();
        const string historyOp = "GetArenaCheerHistory?";
        const string shopOp = "ArenaBuffShopGetInfo?";
        const string pointsOp = "GetArenaBuffPoint?";
        const string history = """
            {"cheerUpHistory":[{"uID":41,"nick":"UGVlciA0MQ==","cheerCnt":2,"prevRank":3,"future":17}],
             "buffShop":{"buffShopList":[{"buffShopID":10001,"enable":0,"stockExtension":8}],"shopLevel":2,"resetCount":1},
             "rootExtension":5}
            """;
        try
        {
            GameSession viewer, other;
            await using (var server = new WarServer(directory, clock: new BattleClock(3)))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                viewer = await Open(admin, "Challenger history fixture");
                other = await Open(admin, "No challenger history");
                Assert.Empty((await FriendSend(client, viewer, historyOp))["cheerUpHistory"]!.AsArray());
                Assert.Empty((await FriendSend(client, viewer, shopOp))["buffShopList"]!.AsArray());
                Assert.Empty((await FriendSend(client, viewer, pointsOp))["updateItemList"]!.AsArray());

                var content = server.Services.GetRequiredService<TimelineContent>();
                var point = server.Services.GetRequiredService<ItemIndexContent>().Items.Single(row => row.ItemId == content.BuffPointItem);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(viewer.Binding.AccountId,
                    "challenger-history-fixture", (account, _) =>
                    {
                        account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = TimelineState.ProgressField, ValueJson = history });
                        InventoryChanges.Add(account, point.ItemId, point.ItemType, point.MaxStack, 775);
                        return new GameMasterMutation<bool>(true, "");
                    });
            }

            await using var restarted = new WarServer(directory, clock: new BattleClock(4));
            using var resumed = restarted.CreateClient();
            var accounts = restarted.Services.GetRequiredService<AccountAdministration>();
            var before = (await accounts.LoadGameAccountAsync(viewer.Binding))!;
            var cheer = Assert.Single((await FriendSend(resumed, viewer, historyOp))["cheerUpHistory"]!.AsArray())!;
            Assert.Equal(2, (int)cheer["cheerCnt"]!);
            Assert.Equal(17, (int)cheer["future"]!);
            var shop = await FriendSend(resumed, viewer, shopOp);
            Assert.Equal(2, (int)shop["shopLevel"]!);
            Assert.Equal(1, (int)shop["resetCount"]!);
            Assert.Equal(8, (int)Assert.Single(shop["buffShopList"]!.AsArray())!["stockExtension"]!);
            var points = await FriendSend(resumed, viewer, pointsOp);
            Assert.Equal(775, (int)points["buffPoint"]!);
            Assert.Equal(112, (int)Assert.Single(points["updateItemList"]!.AsArray())!["id"]!);
            Assert.Empty((await FriendSend(resumed, other, historyOp))["cheerUpHistory"]!.AsArray());
            Assert.Empty((await FriendSend(resumed, other, shopOp))["buffShopList"]!.AsArray());
            Assert.Equal(0, (int)(await FriendSend(resumed, other, pointsOp))["buffPoint"]!);
            var after = (await accounts.LoadGameAccountAsync(viewer.Binding))!;
            Assert.Equal(before.UpdatedAt, after.UpdatedAt);
            Assert.Equal(history, after.Progress.Single(row => row.Name == TimelineState.ProgressField).ValueJson);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
