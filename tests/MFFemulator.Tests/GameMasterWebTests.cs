using System.Net;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed class GameMasterWebTests
{
    [Fact]
    public async Task DomainGrantsGenerateOptionsAndAuditOnlySuccessfulTargetGeneration()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-gm-web", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new TestServer(directory);
            using var client = server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var admin = server.Services.GetRequiredService<IAccountAdministration>();
            var id = await admin.CreateAsync("Target");
            var other = await admin.CreateAsync("Other");
            var service = server.Services.GetRequiredService<GameMasterService>();
            var generation = (await service.ReadAccountAsync(id))!.Generation;
            Assert.All(service.Index.Search("type:8", null), row => Assert.Equal(8, row.ItemType));
            var page = await client.GetStringAsync($"/Items?accountId={id}&query=503008201");
            Assert.Contains("503008201", page);
            var token = Token(page);
            foreach (var (item, version) in new[] { (503008201, generation + 1), (503008201, generation), (2248, generation) })
                await PostAsync(client, token, "Grant", new()
                {
                    ["accountId"] = id.ToString(), ["generation"] = version.ToString(), ["itemId"] = item.ToString()
                });
            var state = (await service.ReadAccountAsync(id))!;
            var artifact = Assert.Single(state.Items, r => r.ItemId == 503008201);
            Assert.False(string.IsNullOrEmpty((string?)JsonNode.Parse(artifact.DetailsJson)!["opt"]));
            Assert.DoesNotContain(state.Items, r => r.ItemId == 2248);
            Assert.DoesNotContain((await service.ReadAccountAsync(other))!.Items, r => r.ItemId == 503008201);
            await using var db = await server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>()
                .CreateDbContextAsync();
            var events = await db.AdministrationEvents.Where(e => e.Operation == "gm.domain.grant")
                .OrderBy(e => e.Id).ToListAsync();
            Assert.Equal(2, events.Count);
            Assert.All(events, e => Assert.Equal(id, e.AccountId));
            Assert.Equal(artifact.InstanceId, (long)JsonNode.Parse(events[0].Details)!["reference"]!);
            var mail = await db.Progress.SingleAsync(r => r.Name == "mailboxMessages" && r.AccountId == id);
            var attachment = Assert.Single(JsonNode.Parse(mail.ValueJson)!.AsArray())!;
            Assert.Equal(2248, (int)attachment["aID"]!);
            Assert.Equal((long)attachment["no"]!, (long)JsonNode.Parse(events[1].Details)!["reference"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ItemSearchInventoryAndBalanceManagementAreAccountScopedAndAudited()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-gm-web", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new TestServer(directory);
            using var client = server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var administration = server.Services.GetRequiredService<IAccountAdministration>();
            var accountA = await administration.CreateAsync("GM A");
            var accountB = await administration.CreateAsync("GM B");

            var page = await client.GetStringAsync($"/Items?accountId={accountA}&query=1000022");
            Assert.Contains("物品与资源", page);
            Assert.Contains("1000022", page);
            Assert.Contains("12.4.1物品目录", page);
            var token = Token(page);

            await PostAsync(client, token, "AdjustItem", new()
            {
                ["accountId"] = accountA.ToString(), ["itemId"] = "1000022", ["delta"] = "333",
                ["query"] = "1000022"
            });
            await PostAsync(client, token, "AdjustBalance", new()
            {
                ["accountId"] = accountA.ToString(), ["resource"] = "gcoin", ["delta"] = "45000",
                ["query"] = "1000022"
            });

            var gm = server.Services.GetRequiredService<IGameMasterStore>();
            var service = server.Services.GetRequiredService<GameMasterService>();
            var catalogEntry = service.Index.Items.Single(x => x.ItemId == 1000022);
            Assert.Equal(3, service.Index.SchemaVersion);
            Assert.Equal(new[] { -1, 1000022 }, service.Index.UnknownDefinitions(
                [(1000022, catalogEntry.ItemType), (-1, 100), (1000022, 0), (-1, 100)]));
            var report = server.Services.GetRequiredService<MFFemulator.Server.Catalog.ItemAudit>();
            Assert.Empty(report.Issues);
            Assert.Equal(service.Index.Items.Count, report.Rows.Count);
            Assert.Equal(GrantRoute.Supply, report.Rows[13515].Grant);
            Assert.Equal(GrantRoute.Selector, report.Rows[2248].Grant);
            Assert.Equal(GrantRoute.Instance, report.Rows[503008201].Grant);
            Assert.Null(report.Rows[13515].Device);
            Assert.Equal("12.4.1", service.Index.ClientVersion);
            Assert.Equal(131, service.Index.TypeRows.Count);
            Assert.Contains(catalogEntry, service.Index.Search(catalogEntry.NameZh, catalogEntry.Category));
            Assert.Single(service.Index.Search("1000022", catalogEntry.Category));
            Assert.Empty(service.Index.Search("1000022", "not-a-category"));
            var stateA = await gm.ReadGameMasterStateAsync(accountA);
            var stateB = await gm.ReadGameMasterStateAsync(accountB);
            Assert.NotNull(stateA);
            Assert.NotNull(stateB);
            var template = server.Services.GetRequiredService<AccountTemplate>();
            var initialQuantity = template.Items.Where(x => x.ItemId == 1000022).Sum(x => x.Quantity);
            Assert.Equal(initialQuantity + 333, stateA.Items.Where(x => x.ItemId == 1000022).Sum(x => x.Quantity));
            Assert.Equal(0, stateB.Items.Where(x => x.ItemId == 1000022).Sum(x => x.Quantity));
            Assert.Equal(template.Balances.Single(x => x.Resource == "gcoin").Amount + 45000,
                stateA.Balances["gcoin"]);
            Assert.Equal(template.Balances.Single(x => x.Resource == "gcoin").Amount, stateB.Balances["gcoin"]);

            var unsupported = service.Index.Items.First(x => !x.AdminStackGrantSupported);
            await Assert.ThrowsAsync<ArgumentException>(() =>
                service.AdjustItemAsync(accountA, unsupported.ItemId, 1));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                service.AdjustBalanceAsync(accountA, "gcoin", long.MinValue));

            var reductionPage = await client.GetStringAsync($"/Items?accountId={accountA}&query=1000022");
            await PostAsync(client, Token(reductionPage), "AdjustItem", new()
            {
                ["accountId"] = accountA.ToString(), ["itemId"] = "1000022", ["delta"] = "-100",
                ["query"] = "1000022"
            });
            var afterReduction = await gm.ReadGameMasterStateAsync(accountA);
            Assert.Equal(initialQuantity + 233,
                afterReduction!.Items.Where(x => x.ItemId == 1000022).Sum(x => x.Quantity));

            await using var db = await server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>()
                .CreateDbContextAsync();
            var events = await db.AdministrationEvents.AsNoTracking().Where(x => x.AccountId == accountA)
                .Where(x => x.Operation.StartsWith("gm.")).OrderBy(x => x.Id).ToListAsync();
            Assert.Equal(new[] { "gm.inventory.adjust", "gm.balance.adjust", "gm.inventory.adjust" },
                events.Select(x => x.Operation));
            Assert.Contains("1000022", events[0].Details);
            Assert.Contains("45000", events[1].Details);

            var failingPage = await client.GetStringAsync($"/Items?accountId={accountA}&query=1000022");
            await PostAsync(client, Token(failingPage), "AdjustItem", new()
            {
                ["accountId"] = accountA.ToString(), ["itemId"] = "1000022", ["delta"] = "-2147483647",
                ["query"] = "1000022"
            });
            var failureHtml = await client.GetStringAsync($"/Items?accountId={accountA}&query=1000022");
            Assert.Contains("未执行", WebUtility.HtmlDecode(failureHtml));
            Assert.Equal(3, await db.AdministrationEvents.AsNoTracking().CountAsync(
                x => x.AccountId == accountA && x.Operation.StartsWith("gm.")));
            Assert.Equal(initialQuantity + 233,
                (await gm.ReadGameMasterStateAsync(accountA))!.Items.Where(x => x.ItemId == 1000022)
                    .Sum(x => x.Quantity));

            var gameAccounts = server.Services.GetRequiredService<AccountAdministration>();
            var session = await gameAccounts.OpenSelectedGameSessionAsync();
            var saved = await gameAccounts.LoadGameAccountAsync(session.Binding);
            var login = server.Services.GetRequiredService<MFFemulator.Server.Protocol.AccountResponses>()
                .Project("Login", saved!, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Assert.Equal(initialQuantity + 233, login["desc"]!["inventory"]!.AsArray()
                .Where(x => (int)x!["id"]! == 1000022).Sum(x => (long)x!["qty"]!));
            Assert.Equal(stateA.Balances["gcoin"], (long)login["desc"]!["ugi"]!["gcoin"]!);
            Assert.Equal(accountA, session.Binding.AccountId);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MultiStackChangesShareGameplayWritesRollbackWithAuditFailureAndSurviveRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-gm-rollback", Guid.NewGuid().ToString("N"));
        long id;
        long initialGold;
        try
        {
            await using (var server = new TestServer(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                var gm = server.Services.GetRequiredService<GameMasterService>();
                id = await accounts.CreateAsync("Rollback and restart");
                var other = await accounts.CreateAsync("Untouched");
                var session = await accounts.OpenSelectedGameSessionAsync();
                initialGold = (await gm.ReadAccountAsync(id))!.Balances["gcoin"];
                await gm.AdjustItemAsync(id, 1000022, 2500);
                var fresh = (await gm.ReadAccountAsync(id))!;
                Assert.Equal(2500, Assert.Single(fresh.Items, x => x.ItemId == 1000022).Quantity);

                // A saved pre-fix account can already have 999-sized stacks.
                // Seed that historical shape without relying on the faulty Add.
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    var first = account.Items.Single(x => x.ItemId == 1000022);
                    first.Quantity = 999;
                    var last = account.Items.Max(x => x.InstanceId);
                    foreach (var quantity in new[] { 999, 502 })
                        account.Items.Add(new AccountItem { AccountId = id, InstanceId = ++last,
                            ItemId = first.ItemId, ItemType = first.ItemType, Quantity = quantity,
                            DetailsJson = first.DetailsJson });
                    return new JsonObject();
                });
                var before = (await gm.ReadAccountAsync(id))!;
                await gm.AdjustItemAsync(id, 1000022, 1);
                var expanded = (await gm.ReadAccountAsync(id))!;
                Assert.Equal(new long[] { 1000, 999, 502 }, expanded.Items.Where(x => x.ItemId == 1000022)
                    .OrderBy(x => x.InstanceId).Select(x => x.Quantity));
                Assert.Equal(before.Items.Select(x => x.InstanceId), expanded.Items.Select(x => x.InstanceId));
                await gm.AdjustItemAsync(id, 1000022, -2101);
                var reduced = (await gm.ReadAccountAsync(id))!;
                Assert.Equal(400, Assert.Single(reduced.Items, x => x.ItemId == 1000022).Quantity);
                Assert.Equal(before.Items.Last(x => x.ItemId == 1000022).InstanceId,
                    reduced.Items.Single(x => x.ItemId == 1000022).InstanceId);

                await using (var db = await server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>()
                    .CreateDbContextAsync())
                {
                    await db.Database.ExecuteSqlRawAsync("""
                        CREATE TRIGGER FailGmAudit BEFORE INSERT ON AdministrationEvents
                        WHEN NEW.Operation LIKE 'gm.%'
                        BEGIN SELECT RAISE(ABORT, 'injected GM audit failure'); END;
                        """);
                    await Assert.ThrowsAsync<DbUpdateException>(() => gm.AdjustItemAsync(id, 1000022, 1600));
                    await Assert.ThrowsAsync<DbUpdateException>(() => gm.AdjustBalanceAsync(id, "gcoin", 12345));
                    var afterFailure = (await gm.ReadAccountAsync(id))!;
                    Assert.Equal(reduced.Items, afterFailure.Items);
                    Assert.Equal(initialGold, afterFailure.Balances["gcoin"]);
                    Assert.Equal(3, await db.AdministrationEvents.CountAsync(x => x.Operation.StartsWith("gm.")));
                    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailGmAudit");
                }

                await Task.WhenAll(
                    gm.AdjustBalanceAsync(id, "gcoin", 200),
                    accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                    {
                        account.Balances.Single(x => x.Resource == "gcoin").Amount += 30;
                        return new JsonObject();
                    }));
                Assert.Equal(initialGold + 230, (await gm.ReadAccountAsync(id))!.Balances["gcoin"]);
                Assert.DoesNotContain((await gm.ReadAccountAsync(other))!.Items, x => x.ItemId == 1000022);
            }

            await using (var restarted = new TestServer(directory))
            {
                using var client = restarted.CreateClient();
                var state = (await restarted.Services.GetRequiredService<GameMasterService>().ReadAccountAsync(id))!;
                Assert.Equal(400, Assert.Single(state.Items, x => x.ItemId == 1000022).Quantity);
                Assert.Equal(initialGold + 230, state.Balances["gcoin"]);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static string Token(string html)
    {
        var match = Regex.Match(html, "name=\\\"__RequestVerificationToken\\\"[^>]*value=\\\"([^\\\"]+)\\\"");
        Assert.True(match.Success);
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static async Task PostAsync(HttpClient client, string token, string handler,
        Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = token;
        using var response = await client.PostAsync($"/Items?handler={handler}", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    private sealed class TestServer(string directory) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseSetting("MFF:DataDirectory", directory);
    }
}
