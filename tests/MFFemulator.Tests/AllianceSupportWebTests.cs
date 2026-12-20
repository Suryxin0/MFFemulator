using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task AllianceSupportTransfersEscrowOnceAcrossCancellationClaimAndRestart()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        string ownerToken, ownerKey, giverToken, giverKey, give;
        long giver, guild;
        const int material = 1020001;
        const int requestId = 10001;
        try
        {
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (ownerToken, ownerKey) = await CreateAccountAsync(server, client);
                var created = await Send(client, ownerToken, ownerKey,
                    $"CreateAlliance?country=cn&guildName={AllianceText("Support")}&cKey=alliance");
                guild = (long)created["guID"]!;
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                giver = await admin.CreateAsync("Alliance supporter");
                await admin.SelectAsync(giver);
                var member = await admin.OpenSelectedGameSessionAsync();
                (giverToken, giverKey) = (member.Binding.Token, member.PacketKey);
                await Send(client, giverToken, giverKey, $"JoinAlliance?guID={guild}&cKey=join");
                await Send(client, ownerToken, ownerKey,
                    $"DecideAllianceReqJoin?guID={guild}&id=1&targetID={giver}&decide=1&cKey=accept");

                var gm = server.Services.GetRequiredService<IGameMasterStore>();
                await SeedSupportAsync(server, giver, material, 120);
                var ownerStarting = await SupportStockAsync(gm, 1, material);
                var startingToken = await SupportStockAsync(gm, giver, 23);
                var requested = await Send(client, ownerToken, ownerKey, $"SetAllianceRequestSupport?reqSrtID={requestId}&cKey=request");
                Assert.Equal(1, (int)requested["dARCnt"]!);
                Assert.Equal(0, (int)Assert.Single(requested["reqSrtmems"]!.AsArray())!["reqSrtItemCnt"]!);
                var list = await Send(client, giverToken, giverKey, "GetMyAllianceRequestSupportInfo?");
                Assert.Equal(1L, (long)Assert.Single(list["reqSrtmems"]!.AsArray())!["uID"]!);

                give = $"GiveAllianceRequestSupport?target=1&reqSrtID={requestId}&supportCnt=3&cKey=first-gift";
                var donated = await Send(client, giverToken, giverKey, give);
                Assert.Equal(3, (int)donated["dASCnt"]!);
                Assert.Equal(15, (int)Assert.Single(donated["rewardList"]!.AsArray())!["qty"]!);
                Assert.Empty(donated["reqSrtmems"]!.AsArray());
                Assert.Equal(startingToken + 15, await SupportStockAsync(gm, giver, 23));
                Assert.Equal(ownerStarting, await SupportStockAsync(gm, 1, material));
                Assert.True(JsonNode.DeepEquals(donated, await Send(client, giverToken, giverKey, give)));
            }

            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var gm = server.Services.GetRequiredService<IGameMasterStore>();
                var before = await SupportStockAsync(gm, 1, material);
                var lobby = await Send(client, ownerToken, ownerKey, $"GetMyAllianceInfo?guID={guild}&lastReqID=0");
                Assert.Equal(60, (int)Assert.Single(lobby["reqSrtmems"]!.AsArray())!["reqSrtItemCnt"]!);
                var noOtherItems = await Send(client, giverToken, giverKey, "GetAllianceRequestSupport?cKey=own-only");
                Assert.Empty(noOtherItems["updateItemList"]!.AsArray());

                const string cancel = "CancelAllianceRequestSupport?cKey=close";
                var closed = await Send(client, ownerToken, ownerKey, cancel);
                Assert.Empty(closed["reqSrtmems"]!.AsArray());
                Assert.Equal(60, (int)Assert.Single(closed["srtMems"]!.AsArray())!["supportItemCnt"]!);
                Assert.Equal(before + 60, await SupportStockAsync(gm, 1, material));
                Assert.True(JsonNode.DeepEquals(closed, await Send(client, ownerToken, ownerKey, cancel)));
                var sameKeyDifferentAction = await Send(client, ownerToken, ownerKey, "GetAllianceRequestSupport?cKey=close");
                Assert.Empty(sameKeyDifferentAction["updateItemList"]!.AsArray());

                await SeedSupportAsync(server, giver, material, 100);
                var live = await SupportStockAsync(gm, giver, material);
                var late = await Send(client, giverToken, giverKey, give);
                Assert.Equal(live, late["updateItemList"]!.AsArray().Where(row => (int?)row?["id"] == material)
                    .Sum(row => (long)row!["qty"]!));

                clock.Now = clock.Now.AddDays(1);
                var newRequest = await Send(client, ownerToken, ownerKey, $"SetAllianceRequestSupport?reqSrtID={requestId}&cKey=next-day");
                Assert.Equal(1, (int)newRequest["dARCnt"]!);
                var full = await Send(client, giverToken, giverKey,
                    $"GiveAllianceRequestSupport?target=1&reqSrtID={requestId}&supportCnt=5&cKey=full-gift");
                Assert.Equal(5, (int)full["dASCnt"]!);
                var received = await Send(client, ownerToken, ownerKey, "GetAllianceRequestSupport?cKey=claim");
                Assert.Equal(100, (int)Assert.Single(received["srtMems"]!.AsArray())!["supportItemCnt"]!);
                Assert.Equal(before + 160, await SupportStockAsync(gm, 1, material));

                await Send(client, ownerToken, ownerKey, cancel);
                Assert.Equal(before + 160, await SupportStockAsync(gm, 1, material));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static Task<long> SeedSupportAsync(WarServer server, long accountId, int itemId, int count)
    {
        var definition = server.Services.GetRequiredService<ItemIndexContent>().Items.Single(item => item.ItemId == itemId);
        return server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(accountId, "alliance-support-fixture",
            (account, _) =>
            {
                InventoryChanges.Add(account, itemId, definition.ItemType, definition.MaxStack, count);
                return new GameMasterMutation<long>(accountId, "");
            });
    }

    private static async Task<long> SupportStockAsync(IGameMasterStore store, long account, int item) =>
        (await store.ReadGameMasterStateAsync(account))!.Items.Where(row => row.ItemId == item).Sum(row => row.Quantity);
}
