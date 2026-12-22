using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.GiantBoss;

public enum GiantBossOutcome { Victory, Defeat, Cancelled }

public sealed record GiantBossRoomAdmission(int RaidId, int[] ReadyHeroes, int ExtraRewards);
public sealed record GiantBossRoomResult(GiantBossOutcome Outcome, int[] DeployedHeroes);

// The room service supplies stable match identifiers and verifies owner, generation,
// single membership, readiness and final outcome against its actual room state.
public interface IGiantBossSoloRooms
{
    ValueTask<GiantBossRoomAdmission?> ReadAdmissionAsync(AccountSession session, string matchId, CancellationToken token);
    ValueTask<GiantBossRoomResult?> ReadResultAsync(AccountSession session, string matchId, CancellationToken token);
}
