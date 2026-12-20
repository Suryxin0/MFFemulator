namespace MFFemulator.Game.Inventory;

public static class WeightedRewardChoice
{
    public const int UniformWeight = 1_000;

    public static T Pick<T>(IReadOnlyList<T> candidates, Func<T, int> weight, Func<int, int> draw)
    {
        // Keep the native uniform draw bound and candidate order at defaults.
        if (candidates.All(candidate => weight(candidate) == UniformWeight))
            return candidates[draw(candidates.Count)];
        var roll = draw(candidates.Sum(weight));
        return candidates.First(candidate => (roll -= weight(candidate)) < 0);
    }

    public static T Pick<T>(IReadOnlyList<T> candidates, int[]? weights, Func<int, int> draw)
    {
        if (weights is null) return candidates[draw(candidates.Count)];
        var roll = draw(weights.Sum());
        for (var index = 0; index < weights.Length; index++)
            if ((roll -= weights[index]) < 0) return candidates[index];
        throw new InvalidDataException("Reward weights did not cover the draw.");
    }
}
