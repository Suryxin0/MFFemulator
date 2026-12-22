using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record FuturePassSeason(int Id, long Starts, long Ends, int LegendaryGoods, int MythicGoods, int RewardGroup);
public sealed record FuturePassStep(int Id, int Points, int Price);
public sealed record FuturePassActivity(int Id, int StageType, int[] Points);
public sealed record FuturePassReward(int Group, int Id, int Step, int Grade, ShopReward Reward);
public sealed record WeeklyPassWindow(int Id, long Starts, long Ends, long WholeEnds, int PremiumGoods);
public sealed record WeeklyPassReward(int PassId, int Step, int Points, ShopReward[] Free, ShopReward[] Premium);
public sealed record WeeklyPassMission(int PassId, int Id, int Activity, int Goal, int Value1, int Value2, int PassPoints);
public sealed record PassGoods(int Id, int Ability, JsonObject Row);

public sealed record PassContent(int SchemaVersion, string SourceVersion, string BundleSha256,
    string SourceShopVersion, string SourceShopSha256, int FutureUnlockStage, int WeeklyUnlockStage, int WeeklyUnlockLevel,
    FuturePassSeason[] Seasons, FuturePassStep[] FutureSteps, FuturePassActivity[] FutureActivities,
    FuturePassReward[] FutureRewards, WeeklyPassWindow[] WeeklyWindows, WeeklyPassReward[] WeeklyRewards,
    WeeklyPassMission[] WeeklyMissions, PassGoods[] Goods)
{
    public FuturePassSeason? FutureAt(long now) => Seasons.SingleOrDefault(row => row.Starts <= now && now < row.Ends);
    public WeeklyPassWindow? WeeklyAt(long now) => WeeklyWindows.SingleOrDefault(row => row.Starts <= now && now < row.Ends);

    public static PassContent Load(string path, ItemIndexContent items)
    {
        using var source = File.OpenRead(path);
        using var gzip = new GZipStream(source, CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<PassContent>(gzip, JsonSerializerOptions.Web);
        if (data is null || data.SchemaVersion != 1 || data.SourceVersion != items.ClientVersion ||
            !string.Equals(data.BundleSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            data.Seasons.Length == 0 || !ValidWindows(data.Seasons.Select(row => (row.Starts, row.Ends))) ||
            !ValidWindows(data.WeeklyWindows.Select(row => (row.Starts, row.Ends))) ||
            data.FutureSteps.Length == 0 || data.FutureSteps.Where((row, index) => row.Id != index + 1).Any() ||
            !data.FutureSteps.Select(row => row.Points).SequenceEqual(data.FutureSteps.Select(row => row.Points).Distinct().Order()) ||
            data.FutureSteps.Any(row => row.Price < 0 || row.Points < 0) ||
            data.FutureActivities.Any(row => row.Points.Length != 3 || row.Points.Any(points => points < 0)) ||
            data.FutureRewards.Any(row => row.Reward.Quantity <= 0 || row.Step <= 0 || row.Step > data.FutureSteps.Length ||
                row.Grade is < 0 or > 2) ||
            data.FutureRewards.Select(row => (row.Group, row.Grade, row.Step)).Distinct().Count() != data.FutureRewards.Length ||
            data.WeeklyRewards.Select(row => (row.PassId, row.Step)).Distinct().Count() != data.WeeklyRewards.Length ||
            data.WeeklyMissions.Select(row => row.Id).Distinct().Count() != data.WeeklyMissions.Length ||
            data.Goods.Select(row => row.Id).Distinct().Count() != data.Goods.Length ||
            data.Goods.Any(row => row.Id != (int?)row.Row["id"] || (int?)row.Row["pT"] != 6 || (int?)row.Row["price"] <= 0))
            throw new InvalidDataException("Pass definitions do not match the active content.");
        return data;
    }

    private static bool ValidWindows(IEnumerable<(long Starts, long Ends)> windows)
    {
        long previousEnd = 0;
        foreach (var row in windows.OrderBy(row => row.Starts))
        {
            if (row.Starts < previousEnd || row.Starts >= row.Ends) return false;
            previousEnd = row.Ends;
        }
        return true;
    }
}
