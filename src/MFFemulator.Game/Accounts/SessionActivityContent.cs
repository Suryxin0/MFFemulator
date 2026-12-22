using System.Text.Json;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record QuizQuestion(int Options, int Answer, int ShieldExperience, WarReward Correct, WarReward Incorrect);

public sealed record SessionActivityContent(int SchemaVersion, string SourceVersion, string BundleSha256,
    string ProbabilitySha256, int MonthlyGroup, Dictionary<int, Dictionary<int, WarReward>> Attendance,
    Dictionary<int, WarReward> AttendanceOnlyDraws, int QuizUnlockStage, Dictionary<int, QuizQuestion> Quiz)
{
    public static SessionActivityContent Load(string path, ItemIndexContent items)
    {
        var content = JsonSerializer.Deserialize<SessionActivityContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (content is null || content.SchemaVersion != 1 || content.SourceVersion != items.ClientVersion ||
            !string.Equals(content.BundleSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            content.ProbabilitySha256 is not { Length: 64 } || !content.ProbabilitySha256.All(char.IsAsciiHexDigit) ||
            content.Attendance is null || content.AttendanceOnlyDraws is null || content.Quiz is null ||
            content.MonthlyGroup <= 0 || content.QuizUnlockStage <= 0 ||
            !content.Attendance.TryGetValue(content.MonthlyGroup, out var monthly) || monthly.Count == 0 ||
            !monthly.Keys.Order().SequenceEqual(Enumerable.Range(1, monthly.Count)) ||
            content.Attendance.Any(group => group.Key <= 0 || group.Value.Any(row => row.Key <= 0 || !ValidReward(row.Value))) ||
            content.Quiz.Count < DailyQuizService.QuestionsPerDay || content.Quiz.Any(row => row.Key <= 0 ||
                row.Value.Answer <= 0 || row.Value.Answer > row.Value.Options || row.Value.ShieldExperience <= 0 ||
                !ValidReward(row.Value.Correct) || !ValidReward(row.Value.Incorrect)))
            throw new InvalidDataException("Attendance and quiz rules do not match the active content.");
        var inventoryPools = items.Items.Where(item => item.ItemType == 300).Select(item => item.UseValue).ToHashSet();
        var unlisted = content.Attendance.Values.SelectMany(group => group.Values)
            .Where(reward => reward.Type == 300 && !inventoryPools.Contains(reward.Value)).Select(reward => reward.Value);
        if (!content.AttendanceOnlyDraws.Keys.ToHashSet().SetEquals(unlisted) ||
            content.AttendanceOnlyDraws.Values.Any(reward => reward.Type != 100 || !ValidReward(reward) ||
                !items.Items.Any(item => item.ItemId == reward.Value)))
            throw new InvalidDataException("Attendance-only mail does not match the active item index.");
        return content;
    }

    private static bool ValidReward(WarReward reward) => reward.Type > 0 && reward.Value >= 0 && reward.Quantity > 0;
}
