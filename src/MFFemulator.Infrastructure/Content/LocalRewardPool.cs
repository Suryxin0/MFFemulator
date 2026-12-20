using System.Text.Json;
using System.Text.Json.Serialization;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Infrastructure.Content;

// This is a private, optional server setting. It is never copied into the versioned baseline.
public sealed record LocalRewardPool(bool Overridden, ShopReward[] Baseline, ShopReward[] Effective)
{
    public const int Id = 13515;
    public const string FileName = "local-rewards.json";
    private sealed record Entry(int ItemId, int Weight);
    private sealed record Settings(string ClientVersion, string BundleSha256, int PoolId, Entry?[]? Candidates);

    public static LocalRewardPool Load(string directory, ItemIndexContent items, ShopReward[] baseline)
    {
        var path = Path.Combine(directory, FileName);
        var choices = baseline.ToDictionary(x => x.Value);
        var definitions = items.Items.Where(x => choices.ContainsKey(x.ItemId)).ToDictionary(x => x.ItemId);
        var errors = new List<string>();
        foreach (var entry in baseline)
            if (entry.Type != 100 || entry.Quantity != 1 ||
                definitions.GetValueOrDefault(entry.Value) is not { ItemType: 8, Grade: 3 })
                errors.Add($"baseline[{entry.Value}] expected a grade 3 artifact");
        if (errors.Count > 0) throw new InvalidDataException(string.Join(", ", errors));
        Settings config;
        try
        {
            using var input = File.OpenRead(path);
            config = JsonSerializer.Deserialize<Settings>(input, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false
            }) ?? throw new InvalidDataException($"{FileName}: expected an object");
        }
        catch (FileNotFoundException) { return new(false, baseline, baseline); }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{FileName} {error.Path} line {error.LineNumber}: {error.Message}", error);
        }
        if (config.ClientVersion != items.ClientVersion) errors.Add($"clientVersion expected {items.ClientVersion}");
        if (!string.Equals(config.BundleSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase))
            errors.Add("bundleSha256 changed, review candidate IDs and weights before reapplying");
        if (config.PoolId != Id) errors.Add($"poolId expected {Id}");
        if (config.Candidates is not { Length: > 0 }) errors.Add("candidates must not be empty");
        var seen = new HashSet<int>();
        var effective = new List<ShopReward>();
        foreach (var (position, entry) in (config.Candidates ?? []).Index())
        {
            var field = $"candidates[{position}]";
            if (entry is null) { errors.Add($"{field} missing"); continue; }
            if (!seen.Add(entry.ItemId)) errors.Add($"{field}.itemId duplicate {entry.ItemId}");
            if (entry.Weight is < 1 or > 1_000_000) errors.Add($"{field}.weight must be 1..1000000");
            if (choices.TryGetValue(entry.ItemId, out var candidate))
                effective.Add(candidate with { Weight = entry.Weight });
            else errors.Add($"{field}.itemId {entry.ItemId} missing or no longer a candidate of {Id}");
        }
        if (effective.Sum(x => (long)x.Weight) != 1_000_000) errors.Add("candidates.weight total must equal 1000000");
        if (errors.Count > 0) throw new InvalidDataException($"{FileName}: {string.Join(", ", errors)}");
        return new(true, baseline, effective.ToArray());
    }
}
