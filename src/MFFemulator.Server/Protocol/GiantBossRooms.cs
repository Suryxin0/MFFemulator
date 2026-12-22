using MFFemulator.Game.Accounts;
using MFFemulator.Game.GiantBoss;

namespace MFFemulator.Server.Protocol;

// Outcomes are reported by the room host.
public sealed record GiantBossRoomEvent(string Event, int Room, long Uid, int? Generation, int Raid, bool Ready,
    int[]? Heroes);

public sealed class GiantBossRooms(GiantBossContent content, ILogger<GiantBossRooms> log) : IGiantBossSoloRooms
{
    private sealed class Match(GiantBossRoomEvent state)
    {
        public readonly string Id = Guid.NewGuid().ToString("N");
        public GiantBossRoomEvent State = state;
        public GiantBossRoomAdmission? Admission;
        public GiantBossRoomResult? Result;
        public bool Closed;
        public bool BelongsTo(AccountSession session) =>
            State.Uid == session.AccountId && State.Generation == session.Generation;
    }

    private readonly Lock gate = new();
    private readonly Dictionary<int, Match> byRoom = [];
    private readonly Dictionary<string, Match> byMatch = [];
    private int port;
    public int Port => Volatile.Read(ref port);

    internal void SetPort(int value) => Volatile.Write(ref port, value);

    public void Observe(GiantBossRoomEvent message)
    {
        lock (gate)
        {
            if (message.Event is "win" or "loss" or "exit")
                log.LogInformation("GBR room terminal event={Event} room={Room} raid={Raid}",
                    message.Event, message.Room, message.Raid);
            if (message.Generation is null || message.Room <= 0) return;
            if (message.Event == "create")
            {
                if (byRoom.ContainsKey(message.Room)) return;
                var created = new Match(message);
                byRoom.Add(message.Room, created);
                byMatch.Add(created.Id, created);
                return;
            }
            if (!byRoom.TryGetValue(message.Room, out var match)) return;
            if (match.State.Uid != message.Uid || match.State.Generation != message.Generation)
            {
                log.LogInformation("GBR room event ignored because the owner or generation did not match");
                return;
            }
            if (message.Event is "close" or "exit")
            {
                match.Closed = true;
                if (match.Admission is null)
                {
                    Remove(match);
                    return;
                }
            }
            if (match.Result is not null) return;
            if (message.Event == "update")
            {
                if (match.Admission is null) match.State = message;
                return;
            }
            if (message.Event == "close") return;
            if (match.Admission is not { } admission || !Matches(message.Raid, admission.RaidId))
            {
                log.LogInformation("GBR terminal ignored admission={Admission} messageRaid={MessageRaid} admissionRaid={AdmissionRaid}",
                    match.Admission is not null, message.Raid, match.Admission?.RaidId);
                return;
            }
            var outcome = message.Event switch
            {
                "win" => GiantBossOutcome.Victory,
                "loss" => GiantBossOutcome.Defeat,
                "exit" => GiantBossOutcome.Cancelled,
                _ => (GiantBossOutcome?)null
            };
            if (outcome is { } result)
            {
                match.Result = new(result, message.Heroes ?? []);
                log.LogInformation("GBR room result stored room={Room} outcome={Outcome}", message.Room, result);
            }
        }
    }

    private bool Matches(int roomRaid, int soloRaid) =>
        roomRaid == 0 || roomRaid == soloRaid ||
        content.Stages.TryGetValue(roomRaid, out var source) &&
        content.Stages.TryGetValue(soloRaid, out var target) &&
        source.Day == target.Day && source.Difficulty == target.Difficulty;

    public string? Prepare(AccountSession session, int room, int raid, int extra)
    {
        lock (gate)
        {
            if (!byRoom.TryGetValue(room, out var match))
            {
                log.LogWarning("Solo raid room not found");
                return null;
            }
            if (!match.BelongsTo(session) || match.Closed || !match.State.Ready ||
                match.State.Heroes is not { Length: > 0 } heroes || !Matches(match.State.Raid, raid))
            {
                log.LogWarning("Solo raid room mismatch: owner={Owner} closed={Closed} ready={Ready} roster={Roster} stage={Stage}",
                    match.BelongsTo(session), match.Closed, match.State.Ready, match.State.Heroes?.Length,
                    Matches(match.State.Raid, raid));
                return null;
            }
            match.Admission ??= new(raid, heroes, extra);
            return match.Id;
        }
    }

    public ValueTask<GiantBossRoomAdmission?> ReadAdmissionAsync(AccountSession session, string matchId, CancellationToken token)
    {
        lock (gate)
            return ValueTask.FromResult(byMatch.TryGetValue(matchId, out var match) && match.BelongsTo(session) &&
                !match.Closed ? match.Admission : null);
    }

    public ValueTask<GiantBossRoomResult?> ReadResultAsync(AccountSession session, string matchId, CancellationToken token)
    {
        lock (gate)
            return ValueTask.FromResult(byMatch.TryGetValue(matchId, out var match) && match.BelongsTo(session)
                ? match.Result : null);
    }

    // Only release a terminal match after the transaction commits. SQLite owns replays from then on.
    public void Settled(string matchId)
    {
        lock (gate)
            if (byMatch.TryGetValue(matchId, out var match) && match.Result is not null) Remove(match);
    }

    private void Remove(Match match)
    {
        byRoom.Remove(match.State.Room);
        byMatch.Remove(match.Id);
    }
}
