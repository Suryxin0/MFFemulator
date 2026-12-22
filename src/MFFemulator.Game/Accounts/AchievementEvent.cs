namespace MFFemulator.Game.Accounts;

internal enum AchievementActivity
{
    ClearStageType = 1,
    TimelineVictory = 4,
    EnhanceSkill = 9,
    ClearStage = 21,
    ClearShadowland = 53,
    AllianceBattle = 68,
    WorldBossHealthClear = 81,
    AllianceGoldDonated = 116,
    AllianceMaterialsDonated = 117,
    AllianceMemberSupported = 118,
    TimelineWinStreak = 120,
    ClearCinematicBattle = 121,
    ClearWorldBoss = 123,
    CombineUru = 154,
    ClearWorldBossEvent = 197,
    CombineStoryPieces = 205,
    DisassembleArtifact = 218,
    ClearZombieSurvival = 256,
    TeamBattleArenaWon = 269,
    UpgradeChip = 291,
    ChangeChipOptions = 292,
}

internal readonly record struct AchievementEvent(AchievementActivity Activity, int? Value1, int? Value2)
{
    internal static void Record(Account account, AchievementActivity kind, int? value1 = null, int? value2 = null, long amount = 1)
    {
        if (amount <= 0) return;
        var key = new AchievementEvent(kind, value1, value2);
        account.AchievementEvents[key] = checked(account.AchievementEvents.GetValueOrDefault(key) + amount);
    }
}
