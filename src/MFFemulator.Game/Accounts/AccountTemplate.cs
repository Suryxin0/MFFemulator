namespace MFFemulator.Game.Accounts;

public sealed record AccountTemplate(
    string Id,
    string SourceClientVersion,
    string TargetClientVersion,
    string SourceSha256,
    string Verification,
    IReadOnlyList<TemplateBalance> Balances,
    IReadOnlyList<TemplateCharacter> Characters,
    IReadOnlyList<TemplateItem> Items,
    IReadOnlyList<TemplateProgress> Progress);

public sealed record TemplateBalance(string Resource, long Amount);
public sealed record TemplateCharacter(long CharacterId, int Level, long Experience, string DetailsJson);
public sealed record TemplateItem(long InstanceId, int ItemId, int ItemType, long Quantity, string DetailsJson);
public sealed record TemplateProgress(string Name, string ValueJson);
