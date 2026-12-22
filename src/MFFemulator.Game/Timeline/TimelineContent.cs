using System.Text.Json;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Timeline;

public sealed record TimelineLeague(int Id, int PromotionType, int Promotion, int PromotionLeague,
    int DemotionType, int Demotion, int DemotionLeague, int Size);
public sealed record TimelineRankReward(int League, int RankType, int Minimum, int Maximum, WarReward[] Rewards);

public sealed record TimelineContent(int SchemaVersion, string SourceVersion, string BundleSha256, int StartingKeys, int CardGroup,
    int BuffPointItem, int ChallengerPreviewSize, IReadOnlyList<TimelineLeague> Leagues, IReadOnlyList<TimelineRankReward>? RankRewards = null)
{
    public static TimelineContent Load(string path, ItemIndexContent index)
    {
        var content = JsonSerializer.Deserialize<TimelineContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (content is null || content.SchemaVersion != 2 || content.SourceVersion != index.ClientVersion ||
            !string.Equals(content.BundleSha256, index.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            content.StartingKeys <= 0 || content.CardGroup <= 0 || content.ChallengerPreviewSize <= 0 || content.Leagues.Count == 0 ||
            content.Leagues.Select(row => row.Id).Distinct().Count() != content.Leagues.Count ||
            index.Items.All(item => item.ItemId != content.BuffPointItem) ||
            content.RankRewards is not { Count: > 0 })
            throw new InvalidDataException("Timeline data does not match the current item content.");
        return content;
    }
}
