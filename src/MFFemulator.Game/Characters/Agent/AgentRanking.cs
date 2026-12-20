namespace MFFemulator.Game.Characters;

public sealed record AgentRankSource(long AccountId, int Level, int Grade, long LeaderHero, string? Nickname = null);
public sealed record AgentRankEntry(int Rank, AgentRankSource Agent);

public static class AgentRanking
{
    public static AgentRankEntry[] Order(IEnumerable<AgentRankSource> players) =>
        players.OrderByDescending(x => x.Level).ThenBy(x => x.AccountId)
            .Select((x, index) => new AgentRankEntry(index + 1, x)).ToArray();
}
