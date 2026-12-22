using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Server.Protocol;

// Minimal C# implementation of the ProudNet GameRoomServer surface used by
// WorldRaidMulti. The HTTP service remains responsible for the authoritative
// account transaction and this server only reports live room state.
internal sealed class GiantBossProudNetServer(ILogger<GiantBossProudNetServer> log,
    Action<GiantBossRoomEvent> observe, TimeProvider clock) : IAsyncDisposable
{
    private const byte MsgRmi = 1, MsgStartup = 5, MsgConnectionRequest = 8, MsgPing = 33, MsgPong = 35;
    private const byte MsgCompressed = 49;
    private const ushort RmiReliablePing = 64001, RmiShutdown = 64006, RmiPong = 63008, RmiShutdownAck = 63013;
    private const int ErrorOk = 0, MyPlayerGroup = 1, PlayTimeMs = 600_000;
    private const int NextLevel = 2, CountdownMs = 5_000, TimeoutGraceMs = 1_000;
    private const ushort C2SAllocation = 3001, C2SClose = 3002, C2SLogin = 3003, C2SCreate = 3004,
        C2SExit = 3007, C2SSetStage = 3022, C2SSetHero = 3023, C2SSetReady = 3024, C2SStart = 3025,
        C2SLoadScene = 3029, C2SUpdateRoom = 3030, C2SUpdatePlayer = 3031, C2SUpdateView = 3032,
        C2SCreateObject = 3033, C2SDeleteObjects = 3034, C2SSetLoading = 3035, C2SSetDead = 3036,
        C2SEchoMap = 3038, C2SSwitchPublic = 3039, C2SSwitchSecret = 3040, C2SGiveDamage = 3042,
        C2SRpc = 3043;
    private const ushort S2CAllocation = 4001, S2CLogin = 4003, S2CCreate = 4004, S2CExit = 4007,
        S2CSetStage = 4023, S2CSetHero = 4024, S2CSetReady = 4025, S2CStart = 4026, S2CGameOver = 4027,
        S2CLoadScene = 4035, S2CLoadSceneNotify = 4036, S2CUpdateRoom = 4037, S2CUpdateRoomNotify = 4038,
        S2CUpdatePlayer = 4039, S2CUpdatePlayerNotify = 4040, S2CUpdateView = 4041, S2CCreateObject = 4043,
        S2CCreateObjectNotify = 4044, S2CDeleteObjects = 4045, S2CSetLoading = 4047, S2CSetLoadingNotify = 4048,
        S2CSetDead = 4049, S2CSetDeadNotify = 4050, S2CLevelComplete = 4052, S2CEchoMap = 4053,
        S2CGiveDamage = 4058, S2CRpc = 4069;

    private sealed record Profile(long Uid, int Generation, string Ticket, int RepHero, int RepIcon, int ShieldLevel);
    private sealed class Session(TcpClient client, int hostId)
    {
        public readonly TcpClient Client = client;
        public readonly NetworkStream Stream = client.GetStream();
        public readonly int HostId = hostId;
        public readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Profile? Identity;
        public long Uid => Identity!.Uid;
        public string Nick = "AGENT";
        public Room? Room;
        public bool ClockSynced;

        public Task? Deadline;
        private CancellationTokenSource? deadlineCancellation;

        public void ArmDeadline(TimeSpan delay, TimeProvider clock, CancellationToken token)
        {
            CancelDeadline();
            deadlineCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            Deadline = Task.Delay(delay, clock, deadlineCancellation.Token);
        }

        public void CancelDeadline()
        {
            deadlineCancellation?.Cancel();
            deadlineCancellation?.Dispose();
            deadlineCancellation = null;
            Deadline = null;
        }
    }
    private sealed class Room(int number, long uid, int generation, int raid, int stage, User user)
    {
        public int Number = number;
        public long Uid = uid;
        public int Generation = generation;
        public int Raid = raid;
        public int Stage = stage;
        public byte[] RoomData = [];
        public bool Ready = true, GameStarted, LevelLoaded, GameOver;
        public int KeyMobCount = 1, NextViewId = 100;
        public User User = user;
        public Dictionary<int, SceneObject> Objects = [];
    }
    private sealed class User(long uid, int netId, string nick, Hero[] heroes, int repHero, int repIcon, int level)
    {
        public long Uid = uid;
        public int NetId = netId;
        public string Nick = nick;
        public Hero[] Heroes = Pad(heroes);
        public Hero[] Supporters = Pad([]);
        public Hero[] Strikers = Pad([]);
        public bool Ready = true;
        public byte[][] PlayerData = [[], []];
        public int RepHero = repHero, RepIcon = repIcon, Level = level;
        public int Damage;
    }
    private sealed record Hero(int HeroId, int GroupId, int Grade, int Level, int ALevel, int Potential, int Tier, int Striker);
    private sealed class SceneObject(long creator, long owner, int viewId, int group, string prefab, byte[] data, byte[] view, bool key, int unique, int ownerView)
    {
        public long Creator = creator, Owner = owner;
        public int ViewId = viewId, Group = group, UniqueKey = unique, OwnerViewId = ownerView;
        public string Prefab = prefab;
        public ushort Loading;
        public byte[] Data = data, View = view;
        public bool Dead, Key = key;
        public int DeadCount;
    }

    private readonly ConcurrentDictionary<long, Profile> profiles = new();
    private readonly ConcurrentDictionary<int, Session> sessions = new();
    private TcpListener? listener;
    private CancellationTokenSource? stop;
    private Task? acceptLoop;
    // Avoid immediately reusing a room number from the previous listener.
    private int nextHost = 3, nextRoom = RandomNumberGenerator.GetInt32(1001, 1_001_001);
    public int Port { get; private set; }

    public void Register(Account account, string? ticket)
    {
        var info = System.Text.Json.Nodes.JsonNode.Parse(account.Progress.Single(p => p.Name == "accountInfo").ValueJson)!;
        var updated = new Profile(account.Id, account.Generation, ticket ?? string.Empty,
            (int?)info["repHeroId"] ?? 1041000836, (int?)info["repIconId"] ?? 1041000836, (int?)info["sLv"] ?? 70);
        profiles.AddOrUpdate(account.Id, updated, (_, current) =>
        {
            if (current.Generation > updated.Generation) return current;
            return ticket is null && current.Generation == updated.Generation
                ? updated with { Ticket = current.Ticket }
                : updated;
        });
    }

    public void Start(int port, CancellationToken token)
    {
        if (listener is not null) return;
        token.ThrowIfCancellationRequested();
        listener = new TcpListener(System.Net.IPAddress.Loopback, port);
        listener.Start();
        stop = new CancellationTokenSource();
        Port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        acceptLoop = AcceptLoopAsync(stop.Token);
        log.LogInformation("Local C# ProudNet room server listening on loopback port {Port}", Port);
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener!.AcceptTcpClientAsync(token);
                client.NoDelay = true;
                var session = new Session(client, Interlocked.Increment(ref nextHost));
                sessions[session.HostId] = session;
                _ = HandleClientAsync(session, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
    }

    private async Task HandleClientAsync(Session session, CancellationToken serverToken)
    {
        try
        {
            log.LogInformation("GBR TCP accepted session={Session}", session.HostId);
            await SendStartupAsync(session.Stream, serverToken);
            var handshake = false;
            while (!serverToken.IsCancellationRequested)
            {
                var read = ProudFrames.ReadAsync(session.Stream, serverToken);
                // Keep one pending read and let this loop own all room changes and frame writes.
                if (session.Deadline is { } deadline && await Task.WhenAny(read, deadline) == deadline &&
                    deadline.IsCompletedSuccessfully && RecordGameOver(session, victory: false))
                {
                    await SendGameOverAsync(session, victory: false, timeout: true, serverToken);
                }
                var payload = await read;
                if (payload is null) break;
                if (payload.Length == 0) continue;
                var type = payload[0];
                if (!handshake)
                {
                    if (type is MsgConnectionRequest or 6 or 7 or 9 or 10)
                    {
                        await Task.Delay(100, serverToken);
                        await SendConnectSuccessAsync(session, serverToken);
                        handshake = true;
                        log.LogInformation("GBR TCP connection acknowledged session={Session}", session.HostId);
                    }
                    continue;
                }
                if (type == MsgCompressed)
                {
                    payload = ProudFrames.ExpandCompressed(payload);
                    type = payload[0];
                }
                if (type == MsgPing)
                {
                    var reader = new ProudReader(payload[1..]);
                    var clientTime = reader.Remaining >= 8 ? reader.I64() : 0;
                    var pong = new ProudWriter(); pong.I8(MsgPong); pong.I64(clientTime); pong.I64(clock.GetUtcNow().ToUnixTimeMilliseconds()); pong.Scalar(0); pong.I32(0);
                    await SendAsync(session.Stream, pong.ToArray(), serverToken); session.ClockSynced = true; continue;
                }
                if (type != MsgRmi || payload.Length < 3) continue;
                var rmi = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(1, 2));
                var reader2 = new ProudReader(payload[3..]);
                if (rmi == RmiShutdown) { await SendRmiAsync(session, RmiShutdownAck, w => w.I32(0), serverToken); break; }
                if (rmi == RmiReliablePing)
                {
                    if (reader2.Remaining >= 12) reader2.Raw(8);
                    var local = reader2.Remaining >= 4 ? reader2.I32() : 0;
                    await SendRmiAsync(session, RmiPong, w => { w.I32(local); w.I32(0); w.I32(0); }, serverToken); continue;
                }
                await DispatchAsync(session, rmi, reader2, serverToken);
            }
        }
        catch (InvalidDataException)
        {
            log.LogWarning("GBR connection closed after invalid frame session={Session}", session.HostId);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
        catch (Exception ex) { log.LogDebug(ex, "ProudNet room session failed"); }
        finally
        {
            try
            {
                session.CancelDeadline();
                if (session.Room is { } room) ObserveRoom("close", room);
                session.Client.Dispose();
                log.LogInformation("GBR TCP closed session={Session}", session.HostId);
            }
            finally
            {
                session.Completion.TrySetResult();
                sessions.TryRemove(session.HostId, out _);
            }
        }
    }

    private async Task DispatchAsync(Session s, ushort op, ProudReader r, CancellationToken token)
    {
        switch (op)
        {
            case C2SAllocation:
                await SendRmiAsync(s, S2CAllocation, w => { w.U16(ErrorOk); w.String("127.0.0.1"); w.I32(Port); }, token); return;
            case C2SClose: s.Client.Close(); return;
            case C2SLogin: await LoginAsync(s, r, token); return;
            case C2SCreate: await CreateAsync(s, r, token); return;
        }
        if (s.Room is null) return;
        switch (op)
        {
            case C2SExit: await ExitAsync(s, token); break;
            case C2SSetStage: await SetStageAsync(s, r, token); break;
            case C2SSetHero: await SetHeroAsync(s, r, token); break;
            case C2SSetReady: await SetReadyAsync(s, r, token); break;
            case C2SStart: await StartGameAsync(s, token); break;
            case C2SLoadScene: await LoadSceneAsync(s, r, token); break;
            case C2SCreateObject: await CreateObjectAsync(s, r, token); break;
            case C2SSetLoading: await SetLoadingAsync(s, r, token); break;
            case C2SSetDead: await SetDeadAsync(s, r, token); break;
            case C2SUpdateRoom: await UpdateRoomAsync(s, r, token); break;
            case C2SUpdatePlayer: await UpdatePlayerAsync(s, r, token); break;
            case C2SUpdateView: await UpdateViewAsync(s, r, token); break;
            case C2SDeleteObjects: await DeleteObjectsAsync(s, r, token); break;
            case C2SGiveDamage: await GiveDamageAsync(s, r, token); break;
            case C2SEchoMap: await EchoMapAsync(s, r, token); break;
            case C2SRpc: await RpcAsync(s, r, token); break;
            case C2SSwitchPublic: await SendRmiAsync(s, 4054, null, token); break;
            case C2SSwitchSecret: { var password = r.String(); await SendRmiAsync(s, 4055, w => w.String(password), token); break; }
        }
    }

    private async Task LoginAsync(Session s, ProudReader r, CancellationToken token)
    {
        var ticket = r.String(); r.I32(); var uid = (long)r.U64(); var nick = r.String(); r.String(); r.I32();
        if (!profiles.TryGetValue(uid, out var profile) || profile.Ticket.Length == 0 || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(profile.Ticket), Encoding.UTF8.GetBytes(ticket)))
        {
            log.LogWarning("GBR room login failed for session={Session}", s.HostId);
            s.Client.Close();
            return;
        }
        if (s.Room is { } room && (room.Uid != uid || room.Generation != profile.Generation)) return;
        s.Identity = profile;
        s.Nick = string.IsNullOrEmpty(nick) ? "AGENT" : nick;
        log.LogInformation("GBR room login accepted session={Session}", s.HostId);
        await SendRmiAsync(s, S2CLogin, w => w.U16(ErrorOk), token);
    }

    private async Task CreateAsync(Session s, ProudReader r, CancellationToken token)
    {
        if (s.Identity is not { } identity || !profiles.TryGetValue(identity.Uid, out var profile) ||
            identity.Generation != profile.Generation) return;

        r.String(); // Password
        var stage = r.I32();
        var heroes = ReadHeroes(r);
        r.I32(); // Elo
        r.F32(); // Latitude
        r.F32(); // Longitude
        var roomData = r.Bytes();
        var playerData = ReadByteList(r);
        r.I32(); // Room type
        var supporters = ReadHeroes(r);
        r.I32(); // Supporter level
        var raid = r.I32();
        var strikers = ReadHeroes(r);
        var user = new User(s.Uid, s.HostId, s.Nick, heroes, profile.RepHero, profile.RepIcon, profile.ShieldLevel)
        {
            Supporters = Pad(supporters),
            Strikers = Pad(strikers),
            PlayerData = [playerData.ElementAtOrDefault(0) ?? [], playerData.ElementAtOrDefault(1) ?? []]
        };
        var number = Interlocked.Increment(ref nextRoom);
        var room = new Room(number, s.Uid, identity.Generation, raid, stage, user) { RoomData = roomData };
        s.CancelDeadline();
        if (s.Room is { } previous) ObserveRoom("close", previous);
        s.Room = room;
        ObserveRoom("create", room);
        log.LogInformation("GBR room created session={Session} room={Room} raid={Raid}", s.HostId, number, raid);
        await SendRmiAsync(s, S2CCreate, w => { w.U16(ErrorOk); WriteRoom(w, room); WriteUsers(w, [user]); }, token);
    }

    private async Task ExitAsync(Session s, CancellationToken token)
    {
        var room = s.Room!;
        s.CancelDeadline();
        ObserveRoom("exit", room);
        s.Room = null;
        await SendRmiAsync(s, S2CExit, w => { w.U64((ulong)s.Uid); w.U64(0); WriteI32List(w, []); }, token);
    }

    private async Task SetStageAsync(Session s, ProudReader r, CancellationToken token)
    {
        var room = s.Room!;
        room.Stage = r.I32();
        var key = r.I32();
        room.Raid = r.I32();
        ObserveRoom("update", room);
        await SendRmiAsync(s, S2CSetStage, w => { w.I32(room.Stage); w.I32(key); w.I32(room.Raid); }, token);
    }

    private async Task SetHeroAsync(Session s, ProudReader r, CancellationToken token)
    {
        var room = s.Room!;
        var heroes = ReadHeroes(r);
        var strikers = r.Remaining > 0 ? ReadHeroes(r) : [];
        room.User.Heroes = Pad(heroes);
        if (strikers.Length > 0) room.User.Strikers = Pad(strikers);
        ObserveRoom("update", room);
        await SendRmiAsync(s, S2CSetHero, w => { w.U64((ulong)s.Uid); WriteHeroes(w, heroes); }, token);
    }

    private async Task SetReadyAsync(Session s, ProudReader r, CancellationToken token)
    {
        var room = s.Room!;
        room.Ready = room.User.Ready = r.Bool();
        ObserveRoom("update", room);
        await SendRmiAsync(s, S2CSetReady, w => { w.U64((ulong)s.Uid); w.Bool(room.Ready); }, token);
    }

    private async Task StartGameAsync(Session s, CancellationToken token)
    {
        var room = s.Room!;
        s.CancelDeadline();
        room.GameStarted = true;
        room.LevelLoaded = false;
        room.GameOver = false;
        room.Objects.Clear();
        ObserveRoom("update", room);
        await SendRmiAsync(s, S2CStart, w => { w.U16(ErrorOk); w.U64(PlayTimeMs); }, token);
    }

    private async Task LoadSceneAsync(Session s, ProudReader r, CancellationToken token)
    {
        var room = s.Room!;
        room.Stage = r.I32();
        var level = r.I16();
        var option = r.U16();
        room.KeyMobCount = Math.Max(1, r.I32());
        if (option == NextLevel)
        {
            room.LevelLoaded = false;
            room.Objects.Clear();
        }
        await SendRmiAsync(s, S2CLoadScene, w => { w.U16(ErrorOk); w.I32(room.Stage); w.I16(level); }, token);
        await SendRmiAsync(s, S2CLoadSceneNotify, w => { w.I32(room.Stage); w.I16(level); }, token);
    }

    private async Task CreateObjectAsync(Session s, ProudReader r, CancellationToken token)
    {
        var room = s.Room!;
        var obj = new SceneObject(s.Uid, s.Uid, room.NextViewId++, r.U16(), r.String(), r.Bytes(), r.Bytes(),
            r.Bool(), r.I32(), r.I32());
        room.Objects.Add(obj.ViewId, obj);
        await SendRmiAsync(s, S2CCreateObject, w => { w.U16(ErrorOk); WriteObject(w, obj); }, token);
        await SendRmiAsync(s, S2CCreateObjectNotify, w => WriteObject(w, obj), token);
    }

    private async Task SetLoadingAsync(Session s, ProudReader r, CancellationToken token)
    {
        var room = s.Room!;
        var id = r.I32();
        var state = (ushort)r.U16();
        if (room.Objects.TryGetValue(id, out var obj)) obj.Loading = state;
        await SendRmiAsync(s, S2CSetLoading, w => { w.U16(ErrorOk); w.I32(id); w.U16(state); }, token);
        await SendRmiAsync(s, S2CSetLoadingNotify, w => { w.I32(id); w.U16(state); }, token);
        if (!room.GameStarted || room.GameOver || room.LevelLoaded || room.Objects.Count == 0
            || room.Objects.Values.Any(obj => obj.Loading != 1)) return;

        room.LevelLoaded = true;
        var countdown = s.ClockSynced ? CountdownMs : 0;
        var start = s.ClockSynced ? clock.GetUtcNow().ToUnixTimeMilliseconds() + countdown : 0;
        s.ArmDeadline(TimeSpan.FromMilliseconds(PlayTimeMs + countdown + TimeoutGraceMs), clock, token);
        await SendRmiAsync(s, S2CLevelComplete, w => { w.U16(ErrorOk); w.U64((ulong)start); }, token);
    }

    private async Task SetDeadAsync(Session s, ProudReader r, CancellationToken token)
    {
        var room = s.Room!;
        var id = r.I32();
        var dead = r.Bool();
        room.Objects.TryGetValue(id, out var obj);
        if (obj is not null)
        {
            if (dead && !obj.Dead) obj.DeadCount++;
            obj.Dead = dead;
        }
        var victory = dead && obj is { Key: true } &&
            room.Objects.Values.Count(obj => obj.Key && obj.Dead) >= room.KeyMobCount;
        var defeat = dead && obj is { Group: MyPlayerGroup } &&
            room.Objects.Values.Where(obj => obj.Group == MyPlayerGroup).All(obj => obj.Dead);
        var completed = (victory || defeat) && RecordGameOver(s, victory);
        await SendRmiAsync(s, S2CSetDead, w => { w.U16(ErrorOk); w.I32(id); }, token);
        await SendRmiAsync(s, S2CSetDeadNotify, w => { w.I32(id); w.Bool(dead); }, token);
        if (completed) await SendGameOverAsync(s, victory, timeout: false, token);
    }

    private bool RecordGameOver(Session session, bool victory)
    {
        if (session.Room is not { GameStarted: true, GameOver: false } room) return false;
        room.GameOver = true;
        session.CancelDeadline();
        ObserveRoom(victory ? "win" : "loss", room);
        return true;
    }

    private static Task SendGameOverAsync(Session session, bool victory, bool timeout, CancellationToken token) =>
        SendRmiAsync(session, S2CGameOver, writer =>
        {
            writer.U16(ErrorOk);
            writer.Bool(victory);
            writer.U64(10_000);
            WriteUsers(writer, [session.Room!.User]);
            writer.Bool(timeout);
        }, token);

    private void ObserveRoom(string kind, Room room) =>
        observe(new(kind, room.Number, room.Uid, room.Generation, room.Raid, room.Ready, HeroGroups(room.User.Heroes)));

    private async Task UpdateRoomAsync(Session s,ProudReader r,CancellationToken token){var room=s.Room!;room.RoomData=r.Bytes();await SendRmiAsync(s,S2CUpdateRoom,w=>w.U16(ErrorOk),token);await SendRmiAsync(s,S2CUpdateRoomNotify,w=>w.Bytes(room.RoomData),token);}
    private async Task UpdatePlayerAsync(Session s,ProudReader r,CancellationToken token){var room=s.Room!;var i=r.U16();var data=r.Bytes();if(i<2)room.User.PlayerData[i]=data;await SendRmiAsync(s,S2CUpdatePlayer,w=>w.U16(ErrorOk),token);await SendRmiAsync(s,S2CUpdatePlayerNotify,w=>{w.U64((ulong)s.Uid);w.U16(i);w.Bytes(data);},token);}
    private async Task UpdateViewAsync(Session s,ProudReader r,CancellationToken token){var room=s.Room!;var count=r.U16();var ids=new List<int>();for(var i=0;i<count;i++){var id=r.I32();var data=r.Bytes();ids.Add(id);if(room.Objects.TryGetValue(id,out var o))o.View=data;}await SendRmiAsync(s,S2CUpdateView,w=>{w.U16(ErrorOk);WriteI32List(w,ids);},token);}
    private async Task DeleteObjectsAsync(Session s,ProudReader r,CancellationToken token){var ids=ReadI32List(r);foreach(var id in ids)s.Room!.Objects.Remove(id);await SendRmiAsync(s,S2CDeleteObjects,w=>{w.U16(ErrorOk);WriteI32List(w,ids);},token);}
    private async Task GiveDamageAsync(Session s,ProudReader r,CancellationToken token){r.I32();r.I32();var damage=r.I32();var extra=r.Bytes();s.Room!.User.Damage+=Math.Max(0,damage);await SendRmiAsync(s,S2CGiveDamage,w=>{w.I32(s.HostId);w.U16(ErrorOk);w.Bytes(extra);},token);}
    private async Task EchoMapAsync(Session s,ProudReader r,CancellationToken token){var n=r.U16();var rows=new List<(int,byte[])>();for(var i=0;i<n;i++)rows.Add((r.I32(),r.Bytes()));await SendRmiAsync(s,S2CEchoMap,w=>{w.U16(rows.Count);foreach(var row in rows){w.I32(row.Item1);w.Bytes(row.Item2);}},token);}
    private async Task RpcAsync(Session s,ProudReader r,CancellationToken token){var ids=ReadI32List(r);var data=r.Bytes();if(ids.Length==0||ids.Contains(s.HostId))await SendRmiAsync(s,S2CRpc,w=>{w.I32(s.HostId);w.Bytes(data);},token);}

    private static Hero[] ReadHeroes(ProudReader r){var n=r.U16();var result=new Hero[n];for(var i=0;i<n;i++)result[i]=new(r.I32(),r.I32(),r.I32(),r.I32(),r.I32(),r.I32(),r.I32(),r.I32());return result;}
    private static byte[][] ReadByteList(ProudReader r){var n=r.U16();var result=new byte[n][];for(var i=0;i<n;i++)result[i]=r.Bytes();return result;}
    private static int[] ReadI32List(ProudReader r){var n=r.U16();var result=new int[n];for(var i=0;i<n;i++)result[i]=r.I32();return result;}
    private static Hero[] Pad(Hero[] values){var result=new Hero[5];for(var i=0;i<result.Length;i++)result[i]=i<values.Length?values[i]:new(0,0,0,0,0,0,0,0);return result;}
    private static int[] HeroGroups(IEnumerable<Hero> heroes)=>heroes.Select(x=>x.GroupId).Where(x=>x>0).ToArray();
    private static void WriteHeroes(ProudWriter w,IEnumerable<Hero> heroes){var values=heroes.ToArray();w.U16(values.Length);foreach(var h in values){w.I32(h.HeroId);w.I32(h.GroupId);w.I32(h.Grade);w.I32(h.Level);w.I32(h.ALevel);w.I32(h.Potential);w.I32(h.Tier);w.I32(h.Striker);}}
    private static void WriteI32List(ProudWriter w,IEnumerable<int> values){var a=values.ToArray();w.U16(a.Length);foreach(var x in a)w.I32(x);}
    private static void WriteRoom(ProudWriter w,Room room){w.U32((uint)room.Number);w.String("");w.U64((ulong)room.Uid);w.I32(room.Stage);w.I16(0);w.Bytes(room.RoomData);w.U64(0);w.I32(5);w.I32(0);w.Bool(false);w.Bool(true);w.I32(room.Raid);}
    private static void WriteUsers(ProudWriter w,IEnumerable<User> users){var a=users.ToArray();w.U16(a.Length);foreach(var u in a)WriteUser(w,u);}
    private static void WriteUser(ProudWriter w,User u){w.I32(0);w.I32(u.NetId);w.Bool(true);w.String(u.Nick);w.U64((ulong)u.Uid);WriteFixedHeroes(w,u.Heroes);w.I32(0);w.Bool(u.Ready);w.Bool(true);w.Bytes(u.PlayerData[0]);w.Bytes(u.PlayerData[1]);w.I32(0);w.I32(0);w.U64(0);w.I32(u.Damage);w.I32(0);w.I32(0);w.I32(u.RepHero);w.I32(0);w.I32(0);w.I32(u.RepIcon);w.I32(u.Level);w.I32(0);WriteFixedHeroes(w,u.Supporters);WriteFixedHeroes(w,u.Strikers);}
    private static void WriteFixedHeroes(ProudWriter w,Hero[] heroes){foreach(var h in Pad(heroes)){w.I32(h.HeroId);w.I32(h.GroupId);w.I32(h.Grade);w.I32(h.Level);w.I32(h.ALevel);w.I32(h.Potential);w.I32(h.Tier);w.I32(h.Striker);}}
    private static void WriteObject(ProudWriter w,SceneObject o){w.U64((ulong)o.Creator);w.U64((ulong)o.Owner);w.I32(o.ViewId);w.U16(o.Group);w.String(o.Prefab);w.U16(o.Loading);w.Bytes(o.Data);w.Bytes(o.View);w.Bool(o.Dead);w.Bool(o.Key);w.U64(0);w.I32(o.DeadCount);w.I32(o.UniqueKey);w.I32(o.OwnerViewId);}
    private static Task SendStartupAsync(NetworkStream stream, CancellationToken token)
    {
        var writer = new ProudWriter();
        writer.I8(MsgStartup);
        writer.Bool(false); // Server logging
        writer.I8(2); // TCP fallback method
        writer.I32(1_048_576); // Maximum message size
        writer.I32(65_536); // Maximum UDP packet size
        writer.I32(60_000); // Ping timeout
        writer.I32(60_000); // Recovery timeout
        writer.I8(2); // Direct peer start condition
        writer.I32(1_048_576); // Send threshold
        writer.Bool(true); // Nagle algorithm hint
        writer.I32(0);
        writer.I32(0);
        // Preserve all eight option slots before the trailing settings value.
        writer.Raw(new byte[8]);
        writer.I32(0);
        writer.Bytes([]);
        writer.I32(0);
        return SendAsync(stream, writer.ToArray(), token);
    }
    private async Task SendConnectSuccessAsync(Session s,CancellationToken token){var w=new ProudWriter();w.I8(13);w.I32(s.HostId);w.Bytes([]);w.String("127.0.0.1");w.U16(Port);w.Raw(new byte[16]);w.I32(0);w.I32(0);w.I32(0);w.I32(0);await SendAsync(s.Stream,w.ToArray(),token);}
    private static async Task SendRmiAsync(Session s,ushort id,Action<ProudWriter>? body,CancellationToken token){var w=new ProudWriter();w.I8(MsgRmi);w.U16(id);body?.Invoke(w);await SendAsync(s.Stream,w.ToArray(),token);}
    private static async Task SendAsync(NetworkStream stream,byte[] payload,CancellationToken token){var frame=ProudFrames.Write(payload);await stream.WriteAsync(frame,token);await stream.FlushAsync(token);}

    public async ValueTask DisposeAsync()
    {
        using var cancellation = Interlocked.Exchange(ref stop, null);
        if (cancellation is null) return;
        await cancellation.CancelAsync();
        listener!.Stop();
        try
        {
            await acceptLoop!;
        }
        finally
        {
            await Task.WhenAll(sessions.Values.Select(session => session.Completion.Task));
        }
    }
}
