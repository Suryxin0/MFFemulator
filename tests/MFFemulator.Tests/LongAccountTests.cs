using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests(ITestOutputHelper output)
{
    // Synthetic account. Counts only EF commands on this host. No timing threshold in CI.
    [Fact]
    public async Task LongAccountInventorySweepAndBatchDeliveryKeepTheirResults()
    {
        var directory = TemporaryDirectory();
        var reads = 0;
        var writes = 0;
        try
        {
            await using var host = new WarServer(directory);
            await using var server = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.ConfigureDbContext<GameDbContext>(options => options.LogTo(
                    (id, _) => id == RelationalEventId.CommandExecuted, data =>
                    {
                        var sql = ((CommandExecutedEventData)data).Command.CommandText;
                        if (sql.StartsWith("SELECT", StringComparison.Ordinal)) ++reads;
                        else ++writes;
                    }))));
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var store = server.Services.GetRequiredService<IGameMasterStore>();
            var mailbox = server.Services.GetRequiredService<MailboxService>();
            var boxes = server.Services.GetRequiredService<ItemPackageContent>().NonInventoryDraws;
            var gm = server.Services.GetRequiredService<GameMasterDelivery>();
            await gm.GrantAsync(1, (await store.ReadGameMasterStateAsync(1))!.Generation, 503008201);
            var mail = (await Send(client, token, key, "GetMailList?"))["mailList"]!.AsArray();
            var artifact = Assert.Single(mail, entry => (int?)entry?["aID"] == 503008201)!;
            await Send(client, token, key, $"AcquireMailItem?mailNo={artifact["no"]}&chosenType=2&cKey=claim-artifact");
            var serial = (await store.ReadGameMasterStateAsync(1))!.Items.Single(i => i.ItemId == 503008201).InstanceId;
            await Play(client, token, key, 450101, "warmup");
            await store.ExecuteManagementAsync(1, "long-account-fixture", (account, now) =>
            {
                var sample = account.Items.Single(i => i.InstanceId == serial);
                for (var i = 0; i < 2000; i++)
                    account.Items.Add(new AccountItem { AccountId = 1, InstanceId = 200000 + i, Quantity = 1,
                        ItemType = sample.ItemType, ItemId = sample.ItemId, DetailsJson = sample.DetailsJson });
                account.Balances.Single(b => b.Resource == "ge").Amount = 500;
                return new GameMasterMutation<bool>(true, "");
            });
            async Task<T> Measure<T>(string name, Func<Task<T>> operation)
            {
                reads = writes = 0;
                var watch = Stopwatch.StartNew();
                var result = await operation();
                output.WriteLine($"{name} {watch.Elapsed.TotalMilliseconds:F1} ms, EF select {reads}, other {writes}");
                return result;
            }
            Task<JsonObject> Request(string name, string query) => Measure(name, () => Send(client, token, key, query));
            var login = await Request("login", "Login?");
            var ticket = Assert.Single(login["inventory"]!.AsArray(), row => (int?)row?["id"] == 2001)!;
            await Request("lock", $"ItemLockAndUnLock?isn={serial}&ltype=1&cKey=lock");
            var sweep = await Request("sweep", $"UseItem?isn={ticket["isn"]}&itemType=301&stageID=450201&ticketCount=10&hiddenTicketISN=0&cKey=ten");
            Assert.Equal(10, sweep["clearTicketRewardList"]!.AsArray().Count);
            await Measure("deliver", () => store.ExecuteManagementAsync(1, "batch", (account, now) =>
            {
                account.Items.Add(new AccountItem { AccountId = 1, InstanceId = 300000, ItemType = 300,
                    ItemId = 13515, Quantity = 200, DetailsJson = "{}" });
                return new GameMasterMutation<int>(mailbox.RecoverLegacyRandomBoxes(account, boxes, now), "");
            }));
            var mails = (await Request("mail", "GetMailList?"))["mailList"]!.AsArray();
            Assert.Equal(200, mails.Select(row => (long)row!["no"]!).Distinct().Count());
            await Request("relogin", "Login?");
            await using var db = await server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>().CreateDbContextAsync();
            var fragments = await db.Progress.AsNoTracking().Where(p => p.AccountId == 1).ToListAsync();
            output.WriteLine($"db+wal {Directory.GetFiles(directory, "*.db*").Where(p => !p.EndsWith("-shm")).Sum(p => new FileInfo(p).Length)} bytes, " +
                $"progress {fragments.Sum(p => Encoding.UTF8.GetByteCount(p.ValueJson))}, mail {Encoding.UTF8.GetByteCount(fragments.Single(p => p.Name == "mailboxMessages").ValueJson)}, " +
                $"sessions {await db.Sessions.CountAsync()}, runs {await db.StoryRuns.CountAsync()}, receipts {await db.HeroGrowthReceipts.CountAsync()}");
            var item = await db.Items.SingleAsync(i => i.AccountId == 1 && i.InstanceId == serial);
            Assert.Equal(1, (int)JsonNode.Parse(item.DetailsJson)!["lockYN"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
