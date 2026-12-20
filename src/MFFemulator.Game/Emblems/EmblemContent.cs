using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record EmblemDefinition(int EmblemId, int Rarity, int MapId, int EmblemToMapQty);
public sealed record EmblemLevel(int Grade, int MaterialQty1, int MaterialQty2, int CostGold);
public sealed record EmblemReward(int CollectionId, int GradeTotal, int RewardType, int RewardValue, int RewardQty);
public sealed record EmblemSupport(int SlotId, int SlotGroupId, int Level, int Prob, int RewardType, int RewardValue, int RewardQty);
public sealed record EmblemPoolItem(int ItemId, int Qty, int Weight, int Highlight, int Jackpot);
public sealed record EmblemPool(int Type, string Source, EmblemPoolItem[] Candidates);

public sealed record EmblemContent(int SchemaVersion, string SourceVersion, string BundleSha256, string ProbabilityRevision,
    Dictionary<int, EmblemDefinition> Emblems, Dictionary<int, EmblemLevel> Levels, Dictionary<int, int[]> Collections,
    Dictionary<int, EmblemReward[]> Rewards, Dictionary<int, EmblemSupport[]> Support, Dictionary<int, EmblemPool> Pools)
{
    public static EmblemContent Load(string path, ItemIndexContent inventory)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<EmblemContent>(gzip, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Emblem rules are empty.");
        var items = inventory.Items.ToDictionary(x => x.ItemId);
        var poolRewards = data.Rewards.Values.SelectMany(x => x).Where(x => x.RewardType is 300 or 307).ToArray();
        if (data.SchemaVersion != 2 || data.SourceVersion != inventory.ClientVersion ||
            !string.Equals(data.BundleSha256, inventory.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            !data.Levels.Keys.ToHashSet().SetEquals(Enumerable.Range(1, data.Levels.Count)) ||
            data.Emblems.Any(x => x.Key != x.Value.EmblemId || x.Value.Rarity <= 0 ||
                x.Value.EmblemToMapQty <= 0 || !items.ContainsKey(x.Value.MapId)) ||
            data.Levels.Values.Any(x => x.Grade <= 0 || x.MaterialQty1 < 0 || x.MaterialQty2 < 0 || x.CostGold < 0) ||
            !data.Collections.Keys.ToHashSet().SetEquals(data.Rewards.Keys) ||
            data.Collections.Values.Any(x => x.Any(e => !data.Emblems.ContainsKey(e))) ||
            data.Support.Values.Any(x => x.Length == 0 || x.Sum(r => r.Prob) != 10_000 ||
                x.Any(r => r.RewardType != 100 || !items.ContainsKey(r.RewardValue) || r.RewardQty < 1 || r.Prob < 0)) ||
            !data.Pools.Keys.ToHashSet().SetEquals(poolRewards.Select(x => x.RewardValue)) ||
            poolRewards.Any(x => x.RewardQty != 1 || data.Pools[x.RewardValue].Type != x.RewardType) ||
            data.Pools.Any(x => items.GetValueOrDefault(x.Key)?.ItemType != x.Value.Type ||
                items[x.Key].UseValue != x.Key || !ValidPool(x.Value, items)))
            throw new InvalidDataException("Emblem rules do not match the target inventory catalog.");
        return data;
    }

    private static bool ValidPool(EmblemPool pool, Dictionary<int, ItemDefinition> items)
    {
        if (pool.Candidates.Length == 0 || pool.Candidates.Select(x => x.ItemId).Distinct().Count() != pool.Candidates.Length ||
            pool.Candidates.Any(x => x.Qty != 1 || x.Weight < 0 ||
                items.GetValueOrDefault(x.ItemId)?.ItemType is not (7 or 8 or 106 or 122 or >= 200 and <= 207)))
            return false;
        return pool.Type == 300
            ? pool.Source is "official" or "local" && pool.Candidates.Sum(x => x.Weight) == 1_000_000
            : pool.Type == 307 && pool.Source == "choice" && pool.Candidates.All(x => x.Weight == 0);
    }
}
