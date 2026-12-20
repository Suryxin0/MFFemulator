namespace MFFemulator.Game.WorldBoss;

public sealed record RaidPopularityRow(int HeroGroup, int Rank, decimal Rate);

public static class WorldBossPopularity
{
    public static RaidPopularityRow[] Rank(IEnumerable<int> participants)
    {
        var usage = participants.Where(group => group > 0).GroupBy(group => group)
            .Select(group => (Group: group.Key, Count: group.LongCount())).ToArray();
        var total = usage.Sum(row => row.Count);
        return usage.OrderByDescending(row => row.Count).ThenBy(row => row.Group)
            .Select((row, index) => new RaidPopularityRow(row.Group, index + 1, Math.Floor(1_000m * row.Count / total) / 10))
            .ToArray();
    }
}
