using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record GuidedQuest(int Id, int Group, int HeroGroup, int Hero, int Tier, bool Paid,
    int Biometric, int MasteryMaterial, int TierMaterial);
public sealed record GuidedObjective(int Id, int Group, int Prerequisite, int Activity, int Value1, int Value2,
    int Goal, MailReward[] Rewards);
public sealed record GuideTip(int Id, int Stage, MailReward Reward);
public sealed record AcademyStage(int Id, int Next, int Score, MailReward Reward);

public sealed record GuidedTaskContent(int SchemaVersion, string SourceVersion, string BundleSha256,
    int UnlockStage, int TierThreeRequired, int TierThreeLimit, GuidedQuest[] Missions, GuidedObjective[] Objectives,
    GuideTip[] Tips, AcademyStage[] Academy)
{
    internal IReadOnlyDictionary<int, GuidedQuest> Quests { get; } = Missions.ToDictionary(row => row.Id);
    internal IReadOnlyDictionary<(int Group, int Prerequisite), GuidedObjective> Following { get; } =
        Objectives.ToDictionary(row => (row.Group, row.Prerequisite));
    internal IReadOnlyDictionary<int, GuidedObjective> Steps { get; } = Objectives.ToDictionary(row => row.Id);
    internal IReadOnlyDictionary<int, GuideTip> Pages { get; } = Tips.ToDictionary(row => row.Id);
    internal IReadOnlyDictionary<int, AcademyStage> AcademyStages { get; } = Academy.ToDictionary(row => row.Id);

    public static GuidedTaskContent Load(string path, ItemIndexContent items)
    {
        var content = JsonSerializer.Deserialize<GuidedTaskContent>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Guided task content is empty.");
        if (content.SchemaVersion != 1 || content.SourceVersion != items.ClientVersion ||
            content.BundleSha256 != items.Source.BundleSha256 || content.Missions.Length == 0 ||
            content.Tips.Length == 0 || content.Academy.Length == 0 || content.Academy.Any(row =>
                row.Score <= 0 || row.Reward.Quantity <= 0 || !content.AcademyStages.ContainsKey(row.Next)) ||
            content.Objectives.Any(row => row.Goal <= 0 || row.Rewards.Length == 0 ||
                row.Rewards.Any(reward => reward.Quantity <= 0)) ||
            content.Missions.Any(row => !content.Following.ContainsKey((row.Group, 0))) ||
            content.Objectives.Any(row => row.Prerequisite != 0 &&
                content.Steps.GetValueOrDefault(row.Prerequisite)?.Group != row.Group))
            throw new InvalidDataException("Guided tasks do not match the active client content.");
        return content;
    }
}
