using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Story;

internal enum EpicQuestActivity
{
    Iso8Enhanced = 12,
    Iso8Combined = 13,
    CardUpgraded = 41,
    SpecialGearEnhanced = 43,
    GoldSpent = 62,
    UruCombined = 154,
}

public sealed class EpicQuestActivities(WarContent content)
{
    internal static void Record(Account account, EpicQuestActivity activity, long amount)
    {
        if (amount > 0 && account.Progress.Any(row => row.Name == "eqInfo"))
            account.EpicQuestActivities[activity] = checked(account.EpicQuestActivities.GetValueOrDefault(activity) + amount);
    }

    public bool Apply(Account account)
    {
        Record(account, EpicQuestActivity.GoldSpent, account.GoldSpent);
        account.GoldSpent = 0;
        var changed = false;
        foreach (var (activity, count) in account.EpicQuestActivities)
            changed |= EpicQuestService.RecordProgress(account, content, count, quest => quest.Condition == (int)activity);
        account.EpicQuestActivities.Clear();
        return changed;
    }
}
