namespace MFFemulator.Game.Accounts;

public enum DailyAchievementActivity
{
    TimelinePlayed = 3,
    GearUpgraded = 6,
    HeroRecruited = 8,
    Iso8Enhanced = 12,
    Iso8Combined = 13,
    DailyTasksCompleted = 20,
    FriendPointSent = 25,
    CardUpgraded = 41,
    SpecialGearEnhanced = 43,
    WorldBossPlayed = 45,
    WorldBossCleared = 46,
    GoldSpent = 62,
    AllianceBattlePlayed = 68,
    WorldBossUltimatePlayed = 82,
    EnergySpent = 83,
    GiantBossCleared = 122,
    Iso8Equipped = 127,
    DimensionRewardClaimed = 165,
    DimensionCleared = 166,
    StoryCleared = 183,
    OtherworldPlayed = 239,
    TeamBattleArenaPlayed = 268,
    LegendWorldBossCleared = 282,
}

public static class DailyAchievementEvents
{
    public static void Record(Account account, DailyAchievementActivity activity, long quantity = 1)
    {
        if (quantity > 0)
            account.DailyAchievementEvents[activity] = checked(account.DailyAchievementEvents.GetValueOrDefault(activity) + quantity);
    }
}
