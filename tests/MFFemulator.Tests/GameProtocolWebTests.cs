using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MFFemulator.Tests;

public sealed class GameProtocolWebTests
{
    private readonly MffPacketCodec codec = new();

    [Fact]
    public async Task DispatchDiagnosticsDistinguishMatchingHandlersWithoutChangingClientFallback()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-dispatch-logs", Guid.NewGuid().ToString("N"));
        try
        {
            using var logs = new ProtocolLogProbe();
            await using var server = new TestServer(directory);
            await using var host = server.WithWebHostBuilder(b => b.ConfigureLogging(builder => builder.AddProvider(logs)));
            using var client = host.CreateClient();
            await host.Services.GetRequiredService<IAccountAdministration>().CreateAsync("Diagnostics");
            var session = await LoginAsync(client);
            async Task<JsonNode> Fallback(string request)
            {
                using var response = await SendPacketAsync(client,
                    codec.WriteRequest(request, session.PacketKey, session.Binding.Token));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), session.PacketKey, false))!;
            }
            var unknown = await Fallback("NotImplementedYet?private=do-not-log");
            var known = await Fallback("ChangeISODeck?heroGroupID=1&isoDeckNo=99999&cKey=do-not-log");
            foreach (var result in new[] { unknown, known })
            {
                Assert.Equal(1, (int)result["err"]!);
                Assert.Equal("unsupported local operation", (string?)result["desc"]);
            }
            using var malformed = await SendPacketAsync(client, new byte[48]);
            Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
            Assert.Contains(logs.Messages, x => x.Contains("no-matching-handler for NotImplementedYet"));
            Assert.Contains(logs.Messages, x => x.Contains("handler-no-result for ChangeISODeck"));
            Assert.Contains(logs.Messages, x => x.Contains("packet-decoding"));
            Assert.DoesNotContain(logs.Messages, x => x.Contains("do-not-log"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LegacyDisplayFallbacksDoNotBecomeProgressOnUnrelatedSuccessfulWrite()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-legacy-progress", Guid.NewGuid().ToString("N"));
        try
        {
            // During event 9652, login legitimately saves the event's login task.
            var now = new DateTimeOffset(2026, 12, 26, 3, 0, 0, TimeSpan.Zero);
            await using var server = new TestServer(directory, now);
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            var id = await accounts.CreateAsync("Legacy");
            var session = await LoginAsync(client, now);
            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Progress.Where(x => x.AccountId == id && x.Name != "tutorials").ExecuteDeleteAsync();

            // Compatibility is still available on Login/Login2. The actual balance
            // comes from the account, not the starter template.
            await AssertLoginStateAsync(client, session, 340, 0);
            Assert.NotNull(await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                account.Balances.Single(x => x.Resource == "gcoin").Amount += 17;
                // Some existing handlers reserialize a projection without a semantic change.
                var stage = account.Progress.Single(x => x.Name == "stagePlayInfo");
                stage.ValueJson = JsonNode.Parse(stage.ValueJson)!.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
                return new JsonObject();
            }));
            await using (var db = await factory.CreateDbContextAsync())
            {
                Assert.Equal(new[] { "tutorials" },
                    await db.Progress.Where(x => x.AccountId == id).Select(x => x.Name).ToArrayAsync());
                Assert.Equal(17, await db.Balances.Where(x => x.AccountId == id && x.Resource == "gcoin").Select(x => x.Amount).SingleAsync());
            }
            await AssertLoginStateAsync(client, session, 340, 17);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LoginProjectsStoredUniformsWithoutBackfillingLegacyOwnership()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-uniform-tests", Guid.NewGuid().ToString("N"));
        try
        {
            GameSession ownerSession;
            GameSession emptySession;
            GameSession legacySession;
            JsonArray starter;
            await using (var server = new TestServer(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                var owner = await accounts.CreateAsync("Owner");
                var empty = await accounts.CreateAsync("Empty");
                var legacy = await accounts.CreateAsync("Legacy import");
                await accounts.SelectAsync(owner);
                ownerSession = await LoginAsync(client);
                await accounts.SelectAsync(empty);
                emptySession = await LoginAsync(client);
                await accounts.SelectAsync(legacy);
                legacySession = await LoginAsync(client);
                starter = await Costumes(client, ownerSession);
                Assert.Equal(10, starter.Count);
                var contexts = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var db = await contexts.CreateDbContextAsync())
                {
                    var row = await db.Progress.SingleAsync(x => x.AccountId == owner && x.Name == "costumeInfo");
                    var uniforms = JsonNode.Parse(row.ValueJson)!.AsArray();
                    uniforms[0]!["cosExp"] = 600;
                    row.ValueJson = uniforms.ToJsonString();
                    (await db.Progress.SingleAsync(x => x.AccountId == empty && x.Name == "costumeInfo")).ValueJson = "[]";
                    db.Remove(await db.Progress.SingleAsync(x => x.AccountId == legacy && x.Name == "costumeInfo"));
                    await db.SaveChangesAsync();
                }
                // A normal transaction must not turn the compatibility response
                // into persistent ownership on an account from a former schema.
                Assert.NotNull(await accounts.ExecuteAsync<JsonObject>(legacySession.Binding, (_, _) => new JsonObject()));
                await using var after = await contexts.CreateDbContextAsync();
                Assert.False(await after.Progress.AnyAsync(x => x.AccountId == legacy && x.Name == "costumeInfo"));
            }
            await using (var server = new TestServer(directory))
            {
                using var client = server.CreateClient();
                Assert.Equal(600, (int)(await Costumes(client, ownerSession))[0]!["cosExp"]!);
                Assert.Empty(await Costumes(client, emptySession));
                Assert.True(JsonNode.DeepEquals(starter, await Costumes(client, legacySession)));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        async Task<JsonArray> Costumes(HttpClient client, GameSession session)
        {
            using var response = await SendPacketAsync(client,
                codec.WriteRequest("Login?", session.PacketKey, session.Binding.Token));
            response.EnsureSuccessStatusCode();
            var payload = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), session.PacketKey, true));
            return payload!["desc"]!["costumeInfo"]!.AsArray();
        }
    }

    [Fact]
    public async Task HeroRankResponseEchoesRequestedGroupWithoutChangingAccountState()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-rank-tests", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new TestServer(directory);
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            await accounts.CreateAsync("Rank projection");
            var session = await LoginAsync(client);
            var before = (await accounts.LoadGameAccountAsync(session.Binding))!;
            using var evidence = JsonDocument.Parse(File.ReadAllBytes(
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "hero-rank-group-shape.json")));
            foreach (var group in evidence.RootElement.GetProperty("observedRequestedGroups").EnumerateArray())
            {
                var hgi = group.GetInt32();
                using var result = await SendPacketAsync(client,
                    codec.WriteRequest($"ViewEnhancedHeroRank?hgi={hgi}&uID=999999999", session.PacketKey, session.Binding.Token));
                result.EnsureSuccessStatusCode();
                var payload = JsonNode.Parse(codec.ReadResponse(await result.Content.ReadAsByteArrayAsync(), session.PacketKey, false))!;
                Assert.Equal(0, (int)payload["err"]!);
                Assert.Equal(hgi, (int)payload["desc"]!["hgi"]!);
                Assert.Equal(before.Balances.Single(x => x.Resource == "gcoin").Amount,
                    (long)payload["desc"]!["ugi"]!["gcoin"]!);
            }
            var after = (await accounts.LoadGameAccountAsync(session.Binding))!;
            Assert.Equal(before.UpdatedAt, after.UpdatedAt);
            Assert.Equal(before.Progress.Select(x => (x.Name, x.ValueJson)).Order(),
                after.Progress.Select(x => (x.Name, x.ValueJson)).Order());
            Assert.Equal(before.Characters.Select(x => (x.CharacterId, x.DetailsJson)).Order(),
                after.Characters.Select(x => (x.CharacterId, x.DetailsJson)).Order());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CreatedReloggedAndResetAccountsMatchVisibleStarterEvidence()
    {
        using var evidence = JsonDocument.Parse(await File.ReadAllBytesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "starter-observation-12.4.1.json")));
        var observed = evidence.RootElement.GetProperty("observed");
        var directory = Path.Combine(Path.GetTempPath(), "mff-protocol-tests", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new TestServer(directory);
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<IAccountAdministration>();
            var id = await accounts.CreateAsync("E15");
            await CheckStarterAsync();
            await CheckStarterAsync();

            // Change the disposable test account so that a no-op reset cannot pass.
            var contexts = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await contexts.CreateDbContextAsync())
            {
                (await db.Items.SingleAsync(x => x.AccountId == id && x.ItemId == 2001)).Quantity = 1;
                (await db.Characters.FirstAsync(x => x.AccountId == id)).Level = 1;
                await db.SaveChangesAsync();
            }
            await accounts.ResetAsync(id);
            await CheckStarterAsync();

            async Task CheckStarterAsync()
            {
                var session = await LoginAsync(client);
                Assert.Equal(id, session.Binding.AccountId);
                using var login = await SendPacketAsync(client,
                    codec.WriteRequest("Login?", session.PacketKey, session.Binding.Token));
                login.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(codec.ReadResponse(
                    await login.Content.ReadAsByteArrayAsync(), session.PacketKey, true));
                var desc = json.RootElement.GetProperty("desc");
                var ugi = desc.GetProperty("ugi");
                foreach (var key in new[] { "ge", "gmaxE", "gcoin" })
                    Assert.Equal(observed.GetProperty(key).GetInt64(), ugi.GetProperty(key).GetInt64());
                Assert.Equal(observed.GetProperty("cash").GetInt64(),
                    desc.GetProperty("accountInfo").GetProperty("cash").GetInt64());
                Assert.Equal(observed.GetProperty("maxis").GetInt32(), desc.GetProperty("maxis").GetInt32());
                var heroes = desc.GetProperty("heroList");
                Assert.Equal(observed.GetProperty("heroCount").GetInt32(), heroes.GetArrayLength());
                Assert.Equal(observed.GetProperty("heroLevels").EnumerateArray().Select(x => x.GetInt32()).Order(),
                    heroes.EnumerateArray().Select(x => x.GetProperty("lv").GetInt32()).Order());

                // UI slot usage excludes some records. Compare only the two observed consumables.
                var items = desc.GetProperty("inventory").EnumerateArray().ToArray();
                Assert.Equal(2, items.Length);
                Assert.DoesNotContain(items, x => x.GetProperty("id").GetInt32() == 1000022);
                long Quantity(int itemId, int type) => items.Where(x => x.GetProperty("id").GetInt32() == itemId
                    && x.GetProperty("type").GetInt32() == type).Sum(x => x.GetProperty("qty").GetInt64());
                Assert.Equal(observed.GetProperty("clearTickets").GetInt64(), Quantity(2001, 301));
                Assert.Equal(observed.GetProperty("nameChangeTicketPresent").GetBoolean(), Quantity(8002, 306) > 0);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task StartupBindsIndependentPersistedSessionsAndResetInvalidatesOnlyTarget()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-protocol-tests", Guid.NewGuid().ToString("N"));
        try
        {
            GameSession aSession;
            GameSession bSession;
            long a;
            long b;
            await using (var server = new TestServer(directory))
            {
                using var client = server.CreateClient();
                using var version = await client.PostAsync("/NM/GetVersion?cKey=1",
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["platform"] = "0", ["ver"] = "12.4.1"
                    }));
                Assert.Equal(HttpStatusCode.OK, version.StatusCode);
                using var versionJson = JsonDocument.Parse(codec.ReadResponse(
                    await version.Content.ReadAsByteArrayAsync(), null, true));
                Assert.Equal(0, versionJson.RootElement.GetProperty("err").GetInt32());
                var manifest = versionJson.RootElement.GetProperty("desc").GetProperty("ver");
                using var currentFixture = JsonDocument.Parse(await File.ReadAllBytesAsync(
                    Path.Combine(AppContext.BaseDirectory, "Fixtures", "official-get-version-current-manifest.json")));
                var currentResponse = JsonNode.Parse(currentFixture.RootElement.GetProperty("responseJson").GetString()!);
                Assert.True(JsonNode.DeepEquals(currentResponse!["desc"]!["ver"], JsonNode.Parse(manifest.GetRawText())),
                    "The installed client must receive the current resource hashes, not the historical E13 manifest.");
                Assert.Equal(1029, manifest.GetArrayLength());
                Assert.Equal("_common", manifest[0].GetProperty("file").GetString());
                using var unavailable = await client.PostAsync("/NM/PreLogin", new StringContent(""));
                Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
                var administration = server.Services.GetRequiredService<IAccountAdministration>();
                a = await administration.CreateAsync("A");
                aSession = await LoginAsync(client);
                Assert.Equal(a, aSession.Binding.AccountId);
                await AssertLoginStateAsync(client, aSession, 340, 0);
                b = await administration.CreateAsync("B");
                await administration.SelectAsync(b);
                bSession = await LoginAsync(client);
                Assert.Equal(b, bSession.Binding.AccountId);
                await AssertLoginStateAsync(client, bSession, 340, 0);
                var contexts = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var db = await contexts.CreateDbContextAsync())
                {
                    (await db.Balances.SingleAsync(x => x.AccountId == a && x.Resource == "ge")).Amount = 27;
                    (await db.Balances.SingleAsync(x => x.AccountId == a && x.Resource == "gcoin")).Amount = 1234;
                    // Exercise accounts created by the earlier partial-template build.
                    await db.Progress.Where(x => x.AccountId == a
                        && (x.Name == "accountInfo" || x.Name == "ugi" || x.Name == "cardContents"))
                        .ExecuteDeleteAsync();
                    await db.SaveChangesAsync();
                }
                await AssertLoginStateAsync(client, aSession, 27, 1234);
                await AssertLoginStateAsync(client, bSession, 340, 0);
                Assert.NotEqual(aSession.Binding.Token, bSession.Binding.Token);
                Assert.NotEqual(aSession.PacketKey, bSession.PacketKey);
                var bindings = server.Services.GetRequiredService<AccountAdministration>();
                Assert.Equal(a, (await bindings.ResolveGameSessionAsync(aSession.Binding.Token))!.Binding.AccountId);
                Assert.Equal(b, (await bindings.ResolveGameSessionAsync(bSession.Binding.Token))!.Binding.AccountId);
                await AssertHeartbeatAsync(client, aSession);
                await AssertHeartbeatAsync(client, bSession);
                using var check = await SendPacketAsync(client, codec.WriteRequest("CheckAccount?lang=zh_cn", null, ""));
                Assert.Equal(HttpStatusCode.OK, check.StatusCode);
                using var checkJson = JsonDocument.Parse(codec.ReadResponse(await check.Content.ReadAsByteArrayAsync(), null, false));
                Assert.True(checkJson.RootElement.GetProperty("desc").GetProperty("existAccount").GetBoolean());
                using var unknown = await SendPacketAsync(client, codec.WriteRequest("NotImplementedYet?", aSession.PacketKey, aSession.Binding.Token));
                Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
                using var unsupported = JsonDocument.Parse(codec.ReadResponse(
                    await unknown.Content.ReadAsByteArrayAsync(), aSession.PacketKey, false));
                Assert.Equal(1, unsupported.RootElement.GetProperty("err").GetInt32());
                Assert.Equal("unsupported local operation", unsupported.RootElement.GetProperty("desc").GetString());
                using var malformed = await SendPacketAsync(client, new byte[48]);
                Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
            }

            await using (var restarted = new TestServer(directory))
            {
                using var client = restarted.CreateClient();
                var administration = restarted.Services.GetRequiredService<IAccountAdministration>();
                Assert.True(Assert.Single(await administration.ListAsync(), x => x.Id == b).IsSelected);
                Assert.Equal(b, (await LoginAsync(client)).Binding.AccountId);
                await AssertHeartbeatAsync(client, aSession);
                await AssertHeartbeatAsync(client, bSession);
                await AssertLoginStateAsync(client, aSession, 27, 1234);
                await AssertLoginStateAsync(client, bSession, 340, 0);
                await administration.ResetAsync(a);
                using var stale = await SendPacketAsync(client, codec.WriteRequest("IamAlive?", aSession.PacketKey, aSession.Binding.Token));
                Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
                await AssertHeartbeatAsync(client, bSession);
                await administration.SelectAsync(a);
                var fresh = await LoginAsync(client);
                Assert.Equal(a, fresh.Binding.AccountId);
                Assert.NotEqual(aSession.Binding.Token, fresh.Binding.Token);
                await AssertHeartbeatAsync(client, fresh);
                await AssertLoginStateAsync(client, fresh, 340, 0);
                await AssertLoginStateAsync(client, bSession, 340, 0);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MigrationPreservesExistingInternalSessionsAndAccounts()
    {
        var options = new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite("Data Source=:memory:").Options;
        await using var db = new GameDbContext(options);
        await db.Database.OpenConnectionAsync();
        var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261212075219_InitialAccounts");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Accounts (Id, Label, TemplateId, CreatedAt, UpdatedAt, Generation)
            VALUES (1, 'existing', 'reference', 1, 1, 0);
            INSERT INTO Sessions (Token, AccountId, Generation, CreatedAt)
            VALUES ('existing-internal-token', 1, 0, 1);
            """);
        await db.Database.MigrateAsync();
        Assert.Equal("existing", (await db.Accounts.SingleAsync()).Label);
        var session = await db.Sessions.SingleAsync();
        Assert.Equal("existing-internal-token", session.Token);
        Assert.Equal("", session.PacketKey);
    }

    private async Task<GameSession> LoginAsync(HttpClient client, DateTimeOffset? now = null)
    {
        using var response = await client.PostAsync("/NM/PreLogin", new StringContent(""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), null, false));
        Assert.Equal(0, json.RootElement.GetProperty("err").GetInt32());
        var actual = json.RootElement.GetProperty("now").GetInt64();
        if (now is { } fixedTime)
            Assert.Equal(fixedTime.ToUnixTimeSeconds(), actual);
        else
            Assert.InRange(actual, DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds(),
                DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds());
        var desc = json.RootElement.GetProperty("desc");
        var session = desc.GetProperty("sessID").GetString()!;
        var clientId = desc.GetProperty("cID").GetString()!;
        Assert.Equal(30, session.Length);
        Assert.Equal(40, clientId.Length);
        Assert.Empty(desc.GetProperty("notice").EnumerateArray());
        return new GameSession(
            new AccountSession(session[..^8], desc.GetProperty("uID").GetInt64(), 0),
            session[^8..] + clientId[^8..], clientId[..^8],
            desc.GetProperty("apkToken").GetString()!, desc.GetProperty("tek").GetString()!);
    }

    private async Task AssertHeartbeatAsync(HttpClient client, GameSession session)
    {
        using var response = await SendPacketAsync(client,
            codec.WriteRequest($"IamAlive?uID={session.Binding.AccountId}", session.PacketKey, session.Binding.Token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(codec.ReadResponse(
            await response.Content.ReadAsByteArrayAsync(), session.PacketKey, false));
        Assert.Equal("1", json.RootElement.GetProperty("desc").GetString());
    }

    private async Task AssertLoginStateAsync(HttpClient client, GameSession session, long energy, long coin)
    {
        using var login = await SendPacketAsync(client,
            codec.WriteRequest("Login?uID=999999999", session.PacketKey, session.Binding.Token));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var json = JsonDocument.Parse(codec.ReadResponse(
            await login.Content.ReadAsByteArrayAsync(), session.PacketKey, true));
        var desc = json.RootElement.GetProperty("desc");
        var profile = desc.GetProperty("accountInfo");
        Assert.Equal($"Agent{session.Binding.AccountId}", Encoding.UTF8.GetString(
            Convert.FromBase64String(profile.GetProperty("nick").GetString()!)));
        Assert.Equal(energy, profile.GetProperty("e").GetInt64());
        Assert.Equal(coin, profile.GetProperty("coin").GetInt64());
        Assert.Equal(energy, desc.GetProperty("ugi").GetProperty("ge").GetInt64());
        Assert.Equal(coin, desc.GetProperty("ugi").GetProperty("gcoin").GetInt64());
        Assert.True(profile.GetProperty("regTime").GetInt64() > 1797000000);
        Assert.True(profile.GetProperty("eCTime").GetInt64() > 1797000000);
        Assert.Equal(6, desc.GetProperty("heroList").GetArrayLength());
        Assert.Equal(2, desc.GetProperty("inventory").GetArrayLength());
        Assert.Equal(15, profile.GetProperty("heroID").GetArrayLength());
        Assert.Equal(2, desc.GetProperty("introTutorialSkip").GetInt32());
        Assert.Equal(0, desc.GetProperty("unreadMailCount").GetInt32());

        using var login2 = await SendPacketAsync(client,
            codec.WriteRequest("Login2?", session.PacketKey, session.Binding.Token));
        Assert.Equal(HttpStatusCode.OK, login2.StatusCode);
        using var json2 = JsonDocument.Parse(codec.ReadResponse(
            await login2.Content.ReadAsByteArrayAsync(), session.PacketKey, true));
        var desc2 = json2.RootElement.GetProperty("desc");
        Assert.Equal(desc.GetProperty("ugi").GetRawText(), desc2.GetProperty("ugi").GetRawText());
        Assert.Equal(JsonValueKind.Object, desc2.GetProperty("cardContents").ValueKind);
        Assert.Equal("", desc2.GetProperty("forumCharacterID").GetString());
        Assert.Equal("", desc2.GetProperty("ertWinnerUserNickName").GetString());
        Assert.Empty(desc2.GetProperty("itemInPost").EnumerateArray());

        foreach (var operation in new[] { "ViewEnhancedHeroRank", "SyncData", "RenewData", "GetAchievementList", "ChangeNMSCommonLog" })
        {
            using var refresh = await SendPacketAsync(client,
                codec.WriteRequest($"{operation}?uID=999999999", session.PacketKey, session.Binding.Token));
            Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
            using var refreshJson = JsonDocument.Parse(codec.ReadResponse(
                await refresh.Content.ReadAsByteArrayAsync(), session.PacketKey, false));
            var refreshDesc = refreshJson.RootElement.GetProperty("desc");
            if (operation == "ChangeNMSCommonLog")
            {
                Assert.Equal("1", refreshDesc.GetString());
                continue;
            }
            if (operation is "SyncData" or "RenewData")
            {
                Assert.Equal(desc.GetProperty("inventory").GetRawText(), refreshDesc.GetProperty("inventory").GetRawText());
                continue;
            }
            Assert.Equal(desc.GetProperty("ugi").GetRawText(), refreshDesc.GetProperty("ugi").GetRawText());
            if (operation == "GetAchievementList")
            {
                Assert.Equal(energy, refreshDesc.GetProperty("energy").GetInt64());
                Assert.Equal(coin, refreshDesc.GetProperty("coin").GetInt64());
            }
        }
    }

    private static async Task<HttpResponseMessage> SendPacketAsync(HttpClient client, byte[] packet)
    {
        using var form = new MultipartFormDataContent();
        using var content = new ByteArrayContent(packet);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        // Unity can send this part without a filename. Exercise that normal entry point.
        form.Add(content, "bin");
        return await client.PostAsync("/NM/FF", form);
    }

    private sealed class TestServer(string directory, DateTimeOffset? now = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("MFF:DataDirectory", directory);
            // These assertions compare the whole wallet across requests, including the projected countdown.
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(new ProtocolClock(now ?? DateTimeOffset.UtcNow)));
        }
    }

    private sealed class ProtocolClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ProtocolLogProbe : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) =>
            categoryName == "MFFemulator.GameProtocol" ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level)) Messages.Enqueue(formatter(state, exception));
        }
    }
}
