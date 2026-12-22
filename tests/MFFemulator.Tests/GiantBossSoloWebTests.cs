using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.GiantBoss;
using MFFemulator.Game.Story;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task GiantBossSoloUsesLiveRosterAndCommitsOneSettlementAndOneArchiveRoll()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-16T12:00:00Z"));
        string finish;
        long quantity;
        await using var baseServer = fixture.Start(clock, _ => 0);
        await using (var server = baseServer.WithWebHostBuilder(EnableRoomHost))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            await SetGiantBossFixtureBalances(accounts, session);
            await PreparePassAccount(accounts, session, server.Services.GetRequiredService<PassContent>());
            var rooms = server.Services.GetRequiredService<GiantBossRooms>();
            var stage = SoloRaid(server.Services, 4, 4);
            var uid = session.Binding.AccountId;
            var room = new GiantBossRoomEvent("create", 71, uid, session.Binding.Generation, stage.Id, false, [3, 7, 1]);
            var identity = (await Send(http, session, "GetChatLoginHash"))["desc"]!;
            Assert.Equal(uid, (long)identity["uID"]!);
            Assert.Equal(32, ((string)identity["chatLoginKey"]!).Length);
            var servers = (await Send(http, session, "GetWorldRaidMultiServerlist"))["desc"]!["serverList"]!;
            Assert.InRange(rooms.Port, 1, 65535);
            Assert.Equal(rooms.Port, (int)servers[0]!["port"]!);
            Assert.Equal("127.0.0.1", (string)servers[0]!["host"]!);
            var lobby = (await Send(http, session, "GetWorldRaidMultiInfo"))["desc"]!["wrmpi"]!;
            var rotation = lobby["bonusHeroes"]!.AsArray();
            Assert.Equal(4, rotation.Count);
            for (var i = 0; i < rotation.Count; i++)
                Assert.Equal(5, rotation[i]![(i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)]!
                    .AsArray().Select(id => (int)id!).Distinct().Count());
            var start = $"StartWorldRaidMulti?roomNo=71&raidID={stage.Id}&uIDnHeroListnBP={Encode($"{uid}:3-7-1:80")}&cKey=solo";
            rooms.Observe(room);
            Assert.Null(rooms.Prepare(session.Binding, 71, stage.Id, 2));
            rooms.Observe(room with { Event = "update", Ready = true });
            Assert.Null(rooms.Prepare(session.Binding with { Generation = session.Binding.Generation + 1 }, 71, stage.Id, 2));
            Assert.Null(rooms.Prepare(session.Binding with { AccountId = uid + 1 }, 71, stage.Id, 2));
            var begun = (await Send(http, session, start))["desc"]!;
            Assert.Equal(stage.Stage, (int)begun["stageID"]!);
            var key = (int)begun["gameKey"]!;
            Assert.Equal(key, (int)(await Send(http, session, start))["desc"]!["gameKey"]!);
            Assert.Equal((225, 420), GiantBossBalances(await Read(accounts, session)));
            finish = $"FinishWorldRaidMulti?gameKey={key}&finishType=1&cKey=solo-end";
            rooms.Observe(room with { Event = "win", Uid = uid + 1 });
            await Send(http, session, finish, error: 1);
            rooms.Observe(room with { Event = "win" });
            rooms.Observe(room with { Event = "loss" });
            var won = (await Send(http, session, finish))["desc"]!;
            Assert.Equal(3, (int)won["rewardCnt"]!);
            Assert.Equal(3, won["multiRaidRewards"]!.AsArray().Count);
            Assert.Equal(25, (int)won["addFuturePassPoint"]!);
            Assert.Equal(10340002, (int)won["collectionReward"]![0]!["cID"]!);
            Assert.Equal(1, (int)won["collectionReward"]![0]!["qty"]!);
            Assert.Equal(new[] { 1, 3, 7 }, won["wrmpi"]!["usedHeroes"]!.AsArray().Select(h => (int)h!));
            Assert.NotEmpty(won["wrmpi"]!["rewardCnt"]!.AsArray());
            var saved = await Read(accounts, session);
            quantity = saved.Items.Sum(i => i.Quantity);
            var replay = (await Send(http, session, finish))["desc"]!;
            Assert.Null(replay["addFuturePassPoint"]);
            Assert.Null(replay["addShieldExp"]);
            Assert.True(JsonNode.DeepEquals(won["multiRaidRewards"], replay["multiRaidRewards"]));
            Assert.Equal(quantity, (await Read(accounts, session)).Items.Sum(i => i.Quantity));
        }
        clock.Now = clock.Now.AddHours(4);
        await using var restarted = fixture.Start(clock);
        using var client = restarted.CreateClient();
        var admin = Admin(restarted);
        var resumed = await admin.OpenSelectedGameSessionAsync();
        var late = (await Send(client, resumed, finish))["desc"]!;
        Assert.Empty(late["wrmpi"]!["usedHeroes"]!.AsArray());
        Assert.Empty(late["wrmpi"]!["rewardCnt"]!.AsArray());
        Assert.Null(late["addFuturePassPoint"]);
        var current = await Read(admin, resumed);
        Assert.Equal(quantity, current.Items.Sum(i => i.Quantity));
        Assert.Equal(1, restarted.Services.GetRequiredService<StageCollectionService>().Project(current).Quantities[10340002]);
    }

    [Fact]
    public async Task GiantBossSoloResolvesRoomAndBattleRowsOnlyWithinSameDayAndDifficulty()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start(new FixedClock(DateTimeOffset.Parse("2026-12-21T12:00:00Z")));
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        await SetGiantBossFixtureBalances(accounts, session);
        var rooms = server.Services.GetRequiredService<GiantBossRooms>();
        var solo = SoloRaid(server.Services, 2, 3);
        var lobby = server.Services.GetRequiredService<GiantBossContent>().Stages.Values.Single(row =>
            row.Day == solo.Day && row.Difficulty == solo.Difficulty && row.Participants == 3);
        var state = new GiantBossRoomEvent("create", 43, session.Binding.AccountId,
            session.Binding.Generation, lobby.Id, true, [1, 2, 3]);
        rooms.Observe(state);
        Assert.Null(rooms.Prepare(session.Binding, 43, SoloRaid(server.Services, 1, 3).Id, 0));
        Assert.Null(rooms.Prepare(session.Binding, 43, SoloRaid(server.Services, 2, 4).Id, 0));
        var start = $"StartWorldRaidMulti?roomNo=43&raidID={solo.Id}&uIDnHeroListnBP={session.Binding.AccountId}:1-2-3:0";
        var begun = (await Send(http, session, start))["desc"]!;
        Assert.Equal(solo.Stage, (int)begun["stageID"]!);
        Assert.Equal((225, 500), GiantBossBalances(await Read(accounts, session)));
        var key = (int)begun["gameKey"]!;
        var finish = $"FinishWorldRaidMulti?gameKey={key}&finishType=1";
        rooms.Observe(state with { Event = "win", Raid = SoloRaid(server.Services, 2, 4).Id });
        await Send(http, session, finish, error: 1);
        rooms.Observe(state with { Event = "win" });
        var won = (await Send(http, session, finish))["desc"]!;
        Assert.Equal(1, (int)won["rewardCnt"]!);
        Assert.Equal((225, 500), GiantBossBalances(await Read(accounts, session)));
    }

    [Fact]
    public async Task GiantBossSoloRoomLossOverridesRequestedVictoryAndExitRefundsOnce()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-16T12:00:00Z"));
        await using var server = fixture.Start(clock);
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        await SetGiantBossFixtureBalances(accounts, session);
        var rooms = server.Services.GetRequiredService<GiantBossRooms>();
        var stage = SoloRaid(server.Services, 4, 1);
        for (var number = 1; number <= 2; number++)
        {
            var state = new GiantBossRoomEvent("create", number, session.Binding.AccountId,
                session.Binding.Generation, stage.Id, true, [1]);
            rooms.Observe(state);
            var args = Encode($"{session.Binding.AccountId}:1-0-0:35");
            var start = $"StartWorldRaidMulti?roomNo={number}&raidID={stage.Id}&uIDnHeroListnBP={args}&cKey=same";
            var key = (int)(await Send(http, session, start))["desc"]!["gameKey"]!;
            Assert.Equal(465, GiantBossBalances(await Read(accounts, session)).BurningPoints);
            rooms.Observe(state with { Event = number == 1 ? "loss" : "exit" });
            var finish = $"FinishWorldRaidMulti?gameKey={key}&finishType=1";
            var desc = (await Send(http, session, finish))["desc"]!;
            Assert.Empty(desc["multiRaidRewards"]!.AsArray());
            Assert.Empty(desc["collectionReward"]!.AsArray());
            await Send(http, session, finish);
            Assert.Equal((250 - 25 * number, 500), GiantBossBalances(await Read(accounts, session)));
        }
    }

    [Fact]
    public async Task GiantBossProudNetCompletesTwoScenesAndPersistsVictoryThroughHttp()
    {
        using var fixture = await Fixture.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-16T12:00:00Z"));
        string finish;
        JsonNode rewards;
        long inventoryAfter;
        await using var baseServer = fixture.Start(clock, _ => 0);
        await using (var server = baseServer.WithWebHostBuilder(EnableRoomHost))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            await SetGiantBossFixtureBalances(accounts, session);
            var stage = SoloRaid(server.Services, 4, 1);
            using var client = new TcpClient();
            var (stream, room) = await ConnectAndCreateRoom(client, http, session, stage, token);
            var heroes = new ProudWriter();
            heroes.U16(1);
            WriteHero(heroes, 103, 3);
            await SendRoomRmi(stream, 3023, heroes, token);
            var selected = await ReadRoomReply(stream, 4024, token);
            Assert.Equal((ulong)session.Binding.AccountId, selected.U64());
            Assert.Equal(1, selected.U16());
            var ready = new ProudWriter();
            ready.Bool(true);
            await SendRoomRmi(stream, 3024, ready, token);
            await ReadRoomReply(stream, 4025, token);

            var start = $"StartWorldRaidMulti?roomNo={room}&raidID={stage.Id}&uIDnHeroListnBP={session.Binding.AccountId}:3-0-0:35&cKey=wire-start";
            var begun = (await Send(http, session, start))["desc"]!;
            Assert.Equal(stage.Stage, (int)begun["stageID"]!);
            var key = (int)begun["gameKey"]!;
            Assert.Equal(key, (int)(await Send(http, session, start))["desc"]!["gameKey"]!);
            Assert.Equal((225, 465), GiantBossBalances(await Read(accounts, session)));
            finish = $"FinishWorldRaidMulti?gameKey={key}&finishType=1&cKey=wire-finish";
            await Send(http, session, finish, error: 1);

            await StartRoomRound(stream, token);
            await LoadRoomScene(stream, stage.Stage, level: 1, option: 1, token);
            await AddLoadedRoomObject(stream, group: 1, boss: false, token);
            await LoadRoomScene(stream, stage.Stage, level: 2, option: 2, token);
            var boss = await AddLoadedRoomObject(stream, group: 2, boss: true, token);
            await MarkRoomObjectDead(stream, boss, token);
            var outcome = await ReadRoomReply(stream, 4027, token);
            Assert.Equal(0, outcome.U16());
            Assert.True(outcome.Bool());

            var won = (await Send(http, session, finish))["desc"]!;
            Assert.Equal(1, (int)won["finishType"]!);
            Assert.Equal(2, (int)won["rewardCnt"]!);
            Assert.Equal(3, (int)won["wrmpi"]!["usedHeroes"]![0]!);
            Assert.Equal(10340002, (int)won["collectionReward"]![0]!["cID"]!);
            rewards = won["multiRaidRewards"]!.DeepClone();
            var saved = await Read(accounts, session);
            inventoryAfter = saved.Items.Sum(item => item.Quantity);
            Assert.Equal((225, 465), GiantBossBalances(saved));
            Assert.True(JsonNode.DeepEquals(rewards, (await Send(http, session, finish))["desc"]!["multiRaidRewards"]));
            Assert.Equal(inventoryAfter, (await Read(accounts, session)).Items.Sum(item => item.Quantity));
            await server.Services.GetRequiredService<GiantBossRoomHost>().StopAsync(token).WaitAsync(token);
            Assert.Equal(0, server.Services.GetRequiredService<GiantBossRooms>().Port);
            Assert.Null(await ProudFrames.ReadAsync(stream, token));
        }

        await using var restarted = fixture.Start(clock);
        using var reconnected = restarted.CreateClient();
        var admin = Admin(restarted);
        var resumed = await admin.OpenSelectedGameSessionAsync();
        var replay = (await Send(reconnected, resumed, finish))["desc"]!;
        Assert.True(JsonNode.DeepEquals(rewards, replay["multiRaidRewards"]));
        Assert.Null(replay["addShieldExp"]);
        var current = await Read(admin, resumed);
        Assert.Equal((225, 465), GiantBossBalances(current));
        Assert.Equal(inventoryAfter, current.Items.Sum(item => item.Quantity));
        Assert.Equal(1, restarted.Services.GetRequiredService<StageCollectionService>().Project(current).Quantities[10340002]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GiantBossProudNetEndsDefeatAndReturnsBurningPointsOnce(bool timedOut)
    {
        using var fixture = await Fixture.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var clock = new RoomTestClock(DateTimeOffset.Parse("2026-12-16T12:00:00Z"));
        await using var baseServer = fixture.Start(clock);
        await using var server = baseServer.WithWebHostBuilder(EnableRoomHost);
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        await SetGiantBossFixtureBalances(accounts, session);
        var stage = SoloRaid(server.Services, 4, 1);
        using var client = new TcpClient();
        var (stream, room) = await ConnectAndCreateRoom(client, http, session, stage, token);
        var start = $"StartWorldRaidMulti?roomNo={room}&raidID={stage.Id}&uIDnHeroListnBP={session.Binding.AccountId}:1-0-0:35";
        var key = (int)(await Send(http, session, start))["desc"]!["gameKey"]!;
        Assert.Equal((225, 465), GiantBossBalances(await Read(accounts, session)));

        await StartRoomRound(stream, token);
        await LoadRoomScene(stream, stage.Stage, level: 1, option: 1, token);
        var player = await AddLoadedRoomObject(stream, group: 1, boss: false, token);
        var (timer, delay) = await clock.Armed.WaitAsync(token);
        Assert.Equal(TimeSpan.FromSeconds(601), delay);
        if (timedOut) Assert.True(timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
        else await MarkRoomObjectDead(stream, player, token);

        var outcome = await ReadRoomReply(stream, 4027, token);
        Assert.Equal(0, outcome.U16());
        Assert.False(outcome.Bool());
        Assert.Equal(timedOut ? (byte)1 : (byte)0, outcome.Raw(outcome.Remaining)[^1]);

        var finish = $"FinishWorldRaidMulti?gameKey={key}&finishType=1";
        var failed = (await Send(http, session, finish))["desc"]!;
        Assert.Equal(2, (int)failed["finishType"]!);
        Assert.Empty(failed["multiRaidRewards"]!.AsArray());
        await Send(http, session, finish);
        Assert.Equal((225, 500), GiantBossBalances(await Read(accounts, session)));
    }

    private sealed class RoomTestClock(DateTimeOffset now) : TimeProvider
    {
        private readonly TaskCompletionSource<(ITimer Timer, TimeSpan Delay)> armed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<(ITimer Timer, TimeSpan Delay)> Armed => armed.Task;
        public override DateTimeOffset GetUtcNow() => now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
            armed.SetResult((timer, dueTime));
            return timer;
        }
    }

    private static void EnableRoomHost(IWebHostBuilder builder)
    {
        builder.UseSetting("MFF:GiantBoss:Enabled", "true");
        builder.UseSetting("MFF:GiantBoss:Port", "0");
    }

    private static async Task<(NetworkStream Stream, int Room)> ConnectAndCreateRoom(TcpClient client,
        HttpClient http, GameSession session, GiantBossStage stage, CancellationToken token)
    {
        var identity = (await Send(http, session, "GetChatLoginHash"))["desc"]!;
        var servers = (await Send(http, session, "GetWorldRaidMultiServerlist"))["desc"]!["serverList"]!;
        await client.ConnectAsync((string)servers[0]!["host"]!, (int)servers[0]!["port"]!, token);
        var stream = client.GetStream();
        var startup = await ProudFrames.ReadAsync(stream, token);
        Assert.NotNull(startup);
        Assert.Equal(50, startup.Length);
        Assert.Equal(5, startup[0]);
        await stream.WriteAsync(ProudFrames.Write([8]), token);
        Assert.Equal(13, (await ProudFrames.ReadAsync(stream, token))![0]);

        var login = new ProudWriter();
        login.String((string)identity["chatLoginKey"]!);
        login.I32(0);
        login.U64((ulong)session.Binding.AccountId);
        login.String((string)identity["nick"]!);
        login.String("1");
        login.I32(1);
        await SendRoomRmi(stream, 3003, login, token);
        Assert.Equal(0, (await ReadRoomReply(stream, 4003, token)).U16());

        var create = new ProudWriter();
        create.String("");
        create.I32(stage.Stage);
        create.U16(1);
        WriteHero(create, 101, 1);
        create.I32(0);
        create.F32(0);
        create.F32(0);
        create.Bytes([]);
        create.U16(2);
        create.Bytes([]);
        create.Bytes([]);
        create.I32(5);
        create.U16(0);
        create.I32(0);
        create.I32(stage.Id);
        create.U16(0);
        await SendRoomRmi(stream, 3004, create, token, compressed: true);
        var created = await ReadRoomReply(stream, 4004, token);
        Assert.Equal(0, created.U16());
        var room = (int)created.U32();
        Assert.True(room > 0);
        return (stream, room);
    }

    private static async Task StartRoomRound(NetworkStream stream, CancellationToken token)
    {
        await SendRoomRmi(stream, 3025, new ProudWriter(), token);
        var started = await ReadRoomReply(stream, 4026, token);
        Assert.Equal(0, started.U16());
        Assert.Equal(600_000UL, started.U64());
    }

    private static async Task LoadRoomScene(NetworkStream stream, int stage, int level, int option, CancellationToken token)
    {
        var load = new ProudWriter();
        load.I32(stage);
        load.I16(level);
        load.U16(option);
        load.I32(1);
        await SendRoomRmi(stream, 3029, load, token);
        Assert.Equal(0, (await ReadRoomReply(stream, 4035, token)).U16());
        var notified = await ReadRoomReply(stream, 4036, token);
        Assert.Equal(stage, notified.I32());
        Assert.Equal(level, notified.I16());
    }

    private static async Task<int> AddLoadedRoomObject(NetworkStream stream, int group, bool boss, CancellationToken token)
    {
        var create = new ProudWriter();
        create.U16(group);
        create.String(boss ? "boss" : "hero");
        create.Bytes([]);
        create.Bytes([]);
        create.Bool(boss);
        create.I32(1);
        create.I32(0);
        await SendRoomRmi(stream, 3033, create, token);
        Assert.Equal(0, (await ReadRoomReply(stream, 4043, token)).U16());
        var created = await ReadRoomReply(stream, 4044, token);
        created.U64();
        created.U64();
        var id = created.I32();

        var loading = new ProudWriter();
        loading.I32(id);
        loading.U16(1);
        await SendRoomRmi(stream, 3035, loading, token);
        await ReadRoomReply(stream, 4047, token);
        await ReadRoomReply(stream, 4048, token);
        var loaded = await ReadRoomReply(stream, 4052, token);
        Assert.Equal(0, loaded.U16());
        Assert.Equal(0UL, loaded.U64());
        return id;
    }

    private static async Task MarkRoomObjectDead(NetworkStream stream, int id, CancellationToken token)
    {
        var dead = new ProudWriter();
        dead.I32(id);
        dead.Bool(true);
        await SendRoomRmi(stream, 3036, dead, token);
        await ReadRoomReply(stream, 4049, token);
        await ReadRoomReply(stream, 4050, token);
    }

    private static async Task<ProudReader> ReadRoomReply(NetworkStream stream, ushort operation, CancellationToken token)
    {
        var payload = await ProudFrames.ReadAsync(stream, token);
        Assert.NotNull(payload);
        Assert.Equal(1, payload[0]);
        Assert.Equal(operation, BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(1, 2)));
        return new(payload[3..]);
    }

    private static async Task SendRoomRmi(NetworkStream stream, ushort operation, ProudWriter body, CancellationToken token,
        bool compressed = false)
    {
        var payload = new ProudWriter();
        payload.I8(1);
        payload.U16(operation);
        payload.Raw(body.ToArray());
        var bytes = payload.ToArray();
        if (compressed)
        {
            using var buffer = new MemoryStream();
            using (var zlib = new ZLibStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(bytes);
            var envelope = new ProudWriter();
            envelope.I8(49);
            envelope.Scalar((int)buffer.Length);
            envelope.Scalar(bytes.Length);
            envelope.Raw(buffer.ToArray());
            bytes = envelope.ToArray();
        }
        await stream.WriteAsync(ProudFrames.Write(bytes), token);
    }

    private static void WriteHero(ProudWriter writer, int id, int group)
    {
        writer.I32(id); writer.I32(group); writer.I32(6); writer.I32(80);
        writer.I32(6); writer.I32(12); writer.I32(4); writer.I32(0);
    }
}
