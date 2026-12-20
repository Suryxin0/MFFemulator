using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Server.Protocol;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task CinematicDeluxePurchasesActivateInTheBuyReceiptAndPersistAcrossLogin()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            await using var server = new WarServer(directory, clock: clock);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var offers = server.Services.GetRequiredService<ShopCatalog>().Offers;
            var gm = server.Services.GetRequiredService<GameMasterService>();
            await gm.AdjustBalanceAsync(1, "gcashFree", 15_000);
            var initial = (await gm.ReadAccountAsync(1))!.Balances["gcashFree"];

            const int package = 90375, standalone = 30521;
            const string packageRequest = "BuyGoods?goodsID=90375&purchseQty=1&cKey=cinematic-package";
            var receipt = await Send(client, token, key, packageRequest);
            var term = Assert.Single(receipt["newTermService"]!.AsArray())!;
            Assert.Equal(11003, (int)term["newAbilityID"]!);
            Assert.Equal(2, (int)term["newAbilityValue"]!);
            Assert.Equal(4_102_412_400, (long)term["newAbilityExpireTime"]!);
            Assert.Equal(10250037, (int)Assert.Single(receipt["newCostume"]!.AsArray())!["cosID"]!);
            Assert.Equal(0, (int)receipt["isSendMail"]!);
            Assert.True(JsonNode.DeepEquals(receipt, await Send(client, token, key, packageRequest)));

            var second = await Send(client, token, key, "BuyGoods?goodsID=30521&purchseQty=1&cKey=cinematic-entitlement");
            Assert.Equal(11007, (int)Assert.Single(second["newTermService"]!.AsArray())!["newAbilityID"]!);
            var now = clock.Now.ToUnixTimeSeconds();
            Assert.Equal(initial - offers[package].Quote(now, 0) - offers[standalone].Quote(now, 0),
                (await gm.ReadAccountAsync(1))!.Balances["gcashFree"]);
            var attendance = (await Send(client, token, key, "AttendanceInfo?"))["termServiceList"]!.AsArray();
            Assert.Contains(attendance, row => (int?)row?["abilityID"] == 11003 && (int?)row?["value"] == 2);
            Assert.Contains(attendance, row => (int?)row?["abilityID"] == 11007 && (int?)row?["value"] == 2);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
