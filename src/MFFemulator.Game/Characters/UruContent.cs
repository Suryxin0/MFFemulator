using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record UruItem(int Id, int Type, int Grade, int Stack, long Sell, long? Unequip,
    int AwakenGroup, int Next, int Jackpot);
public sealed record UruAmplifyPattern(int Weight, IReadOnlyList<int> Slots);
public sealed record UruAwakenRule(long Coin, int Dust, int DustType, long Quantity, int Chance);
public sealed record UruComposeDisplay(int Hl, int Jp);
public sealed record UruComposePool(int Grade, int Pool, long Coin, IReadOnlyDictionary<int, UruComposeDisplay> Items);
public sealed record UruComposeOutcome(int Id, int Weight);
public sealed record UruComposeWeights(int Pool, IReadOnlyList<UruComposeOutcome> Outcomes);

public sealed record UruContent(string SourceVersion, string BundleSha256, int SlotCount, int UnlockStage,
    long AmpCoin, int AmpBatch, IReadOnlyList<int> Tickets, IReadOnlyDictionary<int, UruItem> Items,
    IReadOnlyList<UruAmplifyPattern> Amp, IReadOnlyDictionary<string, UruAwakenRule> Awaken,
    int ComposeMaterialCount, int ComposeMax, IReadOnlyList<UruComposePool> ComposeCandidates)
{
    public const int ProbabilityScale = 1_000_000;
    public const int TicketType = 341;

    public static UruContent Load(string path, EquipmentContent equipment, ItemIndexContent inventory)
    {
        var result = JsonSerializer.Deserialize<UruContent>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing Uru rules.");
        var catalog = inventory.Items.ToDictionary(i => i.ItemId);
        if (result.SourceVersion != equipment.SourceVersion || result.SourceVersion != inventory.ClientVersion ||
            !string.Equals(result.BundleSha256, equipment.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(result.BundleSha256, inventory.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            result.SlotCount != 5 || result.AmpCoin <= 0 || result.AmpBatch <= 0 || result.UnlockStage <= 0 ||
            result.Amp.Any(p => p.Weight <= 0 || p.Slots.Count == 0 || p.Slots.Distinct().Count() != p.Slots.Count ||
                p.Slots.Any(s => s < 0 || s >= result.SlotCount)) ||
            result.Amp.Sum(p => p.Weight) != ProbabilityScale || result.Items.Count == 0 || result.Tickets.Count == 0 ||
            result.Tickets.Any(id => catalog.GetValueOrDefault(id)?.ItemType != TicketType) ||
            result.Items.Any(pair => pair.Key != pair.Value.Id || catalog.GetValueOrDefault(pair.Key) is not { } item ||
                item.ItemType != pair.Value.Type || item.Grade != pair.Value.Grade || item.MaxStack != pair.Value.Stack ||
                pair.Value.Unequip < 0 || pair.Value.Sell < 0 ||
                (pair.Value.AwakenGroup != 0 && (!result.Items.ContainsKey(pair.Value.Next) || !result.Items.ContainsKey(pair.Value.Jackpot)))) ||
            result.Awaken.Values.Any(x => x.Coin < 0 || x.Quantity <= 0 ||
                x.Chance is < 0 or > ProbabilityScale || catalog.GetValueOrDefault(x.Dust)?.ItemType != x.DustType) ||
            result.ComposeMaterialCount < 2 || result.ComposeMax <= 0 ||
            result.ComposeCandidates.Count == 0 ||
            result.ComposeCandidates.Select(x => x.Pool).Distinct().Count() != result.ComposeCandidates.Count ||
            result.ComposeCandidates.Any(x => x.Coin < 0 || x.Items.Count == 0 || x.Items.Keys.Any(id => !result.Items.ContainsKey(id))))
            throw new InvalidDataException("Uru rules do not match inventory/equipment content.");
        return result;
    }
}

public sealed record UruComposeContent(string TargetVersion, string BundleSha256, string WeightSourceVersion,
    string WeightSourceSha256, string Mode, IReadOnlyDictionary<int, UruComposeWeights> Same,
    IReadOnlyDictionary<int, UruComposeWeights> Batch)
{
    public static UruComposeContent Load(string path, UruContent current)
    {
        var result = JsonSerializer.Deserialize<UruComposeContent>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing Uru compose weights.");
        var pools = current.ComposeCandidates.ToDictionary(x => x.Pool);
        bool Matches(int grade, UruComposeWeights weights, HashSet<int> expected) =>
            pools.TryGetValue(weights.Pool, out var pool) && grade == pool.Grade &&
            expected.SetEquals(pool.Items.Keys) && expected.SetEquals(weights.Outcomes.Select(x => x.Id)) &&
            weights.Outcomes.Count == pool.Items.Count && weights.Outcomes.All(x => x.Weight > 0) &&
            weights.Outcomes.Sum(x => x.Weight) == UruContent.ProbabilityScale;

        var normal = current.Items.Values.Where(x => x.Type == 108).ToArray();
        var maxGrade = normal.Max(x => x.Grade);
        var atCap = current.Items.Values.Where(x => x.Grade == maxGrade).Select(x => x.Id).ToHashSet();
        if (result.TargetVersion != current.SourceVersion || result.BundleSha256 != current.BundleSha256 ||
            (result.Mode == "historical-compatibility" ? result.WeightSourceVersion == result.TargetVersion
                : result.Mode != "current" || result.WeightSourceVersion != result.TargetVersion) ||
            result.WeightSourceSha256.Length != 64 || !result.WeightSourceSha256.All(Uri.IsHexDigit) ||
            !result.Same.Keys.ToHashSet().SetEquals(normal.Select(x => x.Id)) ||
            !result.Batch.Keys.ToHashSet().SetEquals(normal.Select(x => x.Grade)) ||
            normal.Any(x => !Matches(x.Grade, result.Same[x.Id],
                x.Grade == maxGrade ? atCap : [x.Id, checked(x.Id + 1)])) ||
            result.Batch.Any(x => !Matches(x.Key, x.Value, x.Key == maxGrade ? atCap :
                normal.Where(y => y.Grade == x.Key || y.Grade == x.Key + 1).Select(y => y.Id).ToHashSet())))
            throw new InvalidDataException("Uru weights do not fully match the current candidates.");
        return result;
    }
}
