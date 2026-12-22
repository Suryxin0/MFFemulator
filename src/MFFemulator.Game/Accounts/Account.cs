namespace MFFemulator.Game.Accounts;

public sealed class Account
{
    public long Id { get; set; }
    public required string Label { get; set; }
    public required string TemplateId { get; set; }
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
    public int Generation { get; set; }
    public List<AccountBalance> Balances { get; set; } = [];
    public List<AccountCharacter> Characters { get; set; } = [];
    public List<AccountItem> Items { get; set; } = [];
    public List<AccountProgress> Progress { get; set; } = [];
    internal long GoldSpent { get; set; }
    internal long? EnergyClock { get; set; }
    internal (BurningRecovery Rules, long Now)? BurningClock { get; set; }
    internal Dictionary<Story.EpicQuestActivity, long> EpicQuestActivities { get; } = [];
    internal Dictionary<DailyAchievementActivity, long> DailyAchievementEvents { get; } = [];
    internal Dictionary<AchievementEvent, long> AchievementEvents { get; } = [];
    internal bool TimedActivityEventsApplied { get; set; }
}

public sealed class AccountBalance
{
    public long AccountId { get; set; }
    public required string Resource { get; set; }
    public long Amount { get; set; }
}

public sealed class AccountCharacter
{
    public long AccountId { get; set; }
    public long CharacterId { get; set; }
    public int Level { get; set; }
    public long Experience { get; set; }
    public required string DetailsJson { get; set; }
}

public sealed class AccountItem
{
    public long AccountId { get; set; }
    public long InstanceId { get; set; }
    public int ItemId { get; set; }
    public int ItemType { get; set; }
    public long Quantity { get; set; }
    public required string DetailsJson { get; set; }
}

public sealed class AccountProgress
{
    public long AccountId { get; set; }
    public required string Name { get; set; }
    public required string ValueJson { get; set; }
}
