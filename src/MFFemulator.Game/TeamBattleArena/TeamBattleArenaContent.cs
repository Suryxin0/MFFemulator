using System.Text.Json;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.TeamBattleArena;

public sealed record TeamBattleArenaRankReward(int LeagueId, int RankType, int RankMin, int RankMax, int GroupId, WarReward[] Rewards);

public sealed record TeamBattleArenaContent(int SchemaVersion, string SourceVersion, string BundleSha256,
    int Stage, int AutoClearTickets, int CardGroup, int InitialScore, int InitialLeague, int MatchCount, int RewardedPlays,
    int TokenItem, IReadOnlyList<int> RematchPrices, IReadOnlyList<TeamBattleArenaRankReward> RankRewards)
{
    public static TeamBattleArenaContent Load(string path, ItemIndexContent items)
    {
        var result = JsonSerializer.Deserialize<TeamBattleArenaContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (result is null || result.SchemaVersion != 1 || result.SourceVersion != items.ClientVersion ||
            !string.Equals(result.BundleSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            result.Stage <= 0 || result.AutoClearTickets <= 0 || result.CardGroup <= 0 || result.InitialLeague <= 0 || result.MatchCount <= 0 ||
            result.RewardedPlays <= 0 || result.RematchPrices is not { Count: > 0 } || result.RematchPrices.Any(price => price < 0) ||
            result.RankRewards is not { Count: > 0 } || result.RankRewards.Any(row => row.GroupId <= 0 ||
                row.RankMin > row.RankMax || row.Rewards is not { Length: > 0 } || row.Rewards.Any(reward => reward.Quantity <= 0)) ||
            items.Items.All(item => item.ItemId != result.TokenItem))
            throw new InvalidDataException("Team Battle Arena does not match the current client content.");
        return result;
    }

    internal int RematchPrice(int paid) => RematchPrices[Math.Min(paid, RematchPrices.Count - 1)];
}
