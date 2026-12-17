namespace MFFemulator.Game.Characters;

public static class HeroGrowTypes
{
    // HERO_LIST growType is not the current tier. The mapping comes from
    // GrowTypeExtensions.GetStartTier in the target client.
    public static bool IsEpicQuest(int growType) => growType is 3 or 6 or 7 or 12 or 13;

    public static int StartTier(int growType) => growType switch
    {
        1 or 4 or 6 or 12 => 1,
        2 or 3 or 5 or 13 or 14 => 2,
        7 or 8 or 9 or 10 or 11 => 3,
        _ => 0,
    };
}
