using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Infrastructure.Content;

public sealed record RewardProbabilityRow(int Type, int Value, int Minimum, int Maximum, int Weight,
    int Highlight = 0, int Jackpot = 0, string? Label = null);

public sealed record RewardProbabilityPool(string Key, string Group, int Id, string BaselineRevision, bool Independent,
    int Scale, int MinimumWeight, IReadOnlyList<RewardProbabilityRow> Default, string? Mechanics, bool EqualDefault);

public sealed record RewardProbabilityView(RewardProbabilityPool Pool, IReadOnlyList<int> Active,
    IReadOnlyList<int> Saved, bool ActiveOverride, bool SavedOverride, string EditVersion)
{
    public bool Pending => !Active.SequenceEqual(Saved);
}

public sealed record RewardProbabilityStatus(bool ActiveOverride, bool Pending);

// The active file is loaded once. Edits affect new work after restart; existing
// request receipts and committed rewards need no configuration references.
public sealed class RewardConfiguration
{
    public const string FileName = "reward-overrides.json";
    public const int Million = 1_000_000;
    private const int Schema = 1;
    private readonly string path;
    private readonly string clientVersion;
    private readonly string bundleSha256;
    private readonly object gate = new();
    private readonly Dictionary<string, RewardProbabilityPool> pools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Override> active;
    private Dictionary<string, Override> saved;
    private IReadOnlyList<RewardProbabilityPool>? sealedCatalog;

    private static readonly JsonSerializerOptions FileFormat = new(JsonSerializerOptions.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true,
    };

    public RewardConfiguration(string dataDirectory, ItemIndexContent items)
    {
        path = Path.Combine(dataDirectory, FileName);
        clientVersion = items.ClientVersion;
        bundleSha256 = items.Source.BundleSha256;
        active = Read();
        saved = new(active, StringComparer.Ordinal);
    }

    public ShopReward[] ApplyDraw(string scope, string group, int id, ShopReward[] rewards) =>
        Apply(scope, group, id, rewards, reward => new(reward.Type, reward.Value, reward.Quantity, reward.Quantity,
            reward.Weight, reward.Highlight, reward.Jackpot), (reward, weight) => reward with { Weight = weight });

    public ShopReward[] ApplyEqualDraw(string scope, string group, int id, ShopReward[] candidates)
    {
        if (candidates.Length == 0 || candidates.Length > Million)
            throw new InvalidDataException($"{scope}:{id} has no valid equal-weight distribution.");
        var share = Million / candidates.Length;
        var remainder = Million % candidates.Length;
        var defaultInputs = candidates.Select((reward, index) => reward with
        {
            Weight = share + (index < remainder ? 1 : 0),
        }).ToArray();
        var configured = Register(scope, group, id, defaultInputs,
            reward => new(reward.Type, reward.Value, reward.Quantity, reward.Quantity, reward.Weight, reward.Highlight, reward.Jackpot),
            (reward, weight) => reward with { Weight = weight }, Million, false, 0,
            "默认每个候选的概率相同。编辑时使用百万分比权重，恢复默认后回到精确等权。",
            equalDefault: true);
        return configured.SequenceEqual(defaultInputs)
            ? candidates.Select(reward => reward with { Weight = 1 }).ToArray()
            : configured;
    }

    public IReadOnlyDictionary<int, ShopReward[]> ApplyDraws(string scope, string group,
        IReadOnlyDictionary<int, ShopReward[]> draws) =>
        draws.ToDictionary(entry => entry.Key, entry => ApplyDraw(scope, group, entry.Key, entry.Value));

    public int ApplyChance(string scope, string group, int id, string label, int defaultWeight, int scale = Million) =>
        Apply(scope, group, id, new[] { defaultWeight }, weight => new(0, 0, 0, 0, weight, Label: label),
            (_, weight) => weight, scale, independent: true)[0];

    public T[] Apply<T>(string scope, string group, int id, T[] candidates,
        Func<T, RewardProbabilityRow> describe, Func<T, int, T> replace, int scale = Million, bool independent = false,
        int minimumWeight = 0, string? mechanics = null) =>
        Register(scope, group, id, candidates, describe, replace, scale, independent, minimumWeight, mechanics);

    private T[] Register<T>(string scope, string group, int id, T[] candidates,
        Func<T, RewardProbabilityRow> describe, Func<T, int, T> replace, int scale, bool independent,
        int minimumWeight, string? mechanics, bool equalDefault = false)
    {
        var defaults = candidates.Select(describe).ToArray();
        var key = $"{scope}:{id}";
        var definition = new RewardProbabilityPool(key, group, id,
            Digest(new { scale, independent, minimumWeight, equalDefault, defaults }), independent, scale, minimumWeight,
            Array.AsReadOnly(defaults), mechanics, equalDefault);
        if (defaults.Length == 0 || !ValidWeights(definition, defaults.Select(row => row.Weight).ToArray()))
            throw new InvalidDataException($"{FileName}: {key} has invalid baseline weights.");
        lock (gate)
        {
            if (pools.TryGetValue(key, out var registered))
            {
                if (registered.BaselineRevision != definition.BaselineRevision || registered.Group != group)
                    throw new InvalidDataException($"{FileName}: conflicting definitions for {key}.");
            }
            else
            {
                if (sealedCatalog is not null) throw new InvalidOperationException($"Reward pool {key} registered after startup.");
                pools.Add(key, definition);
            }
            if (!active.TryGetValue(key, out var change)) return candidates;
            if (change.BaselineRevision != definition.BaselineRevision || !ValidWeights(definition, change.Weights))
                throw new InvalidDataException($"{FileName}: {key} no longer matches its baseline or contains invalid weights.");
            return candidates.Select((candidate, index) => replace(candidate, change.Weights[index])).ToArray();
        }
    }

    public void Seal()
    {
        lock (gate)
        {
            var missing = active.Keys.Except(pools.Keys, StringComparer.Ordinal).ToArray();
            if (missing.Length != 0)
                throw new InvalidDataException($"{FileName}: unknown pool(s) {string.Join(", ", missing)}.");
            sealedCatalog = SortedPools();
        }
    }

    public RewardProbabilityView? Find(string key)
    {
        lock (gate) return pools.TryGetValue(key, out var pool) ? View(pool) : null;
    }

    public IReadOnlyList<RewardProbabilityPool> Definitions()
    {
        lock (gate) return sealedCatalog ?? SortedPools();
    }

    public IReadOnlyDictionary<string, RewardProbabilityStatus> EditedStatuses()
    {
        lock (gate)
        {
            var edited = new Dictionary<string, RewardProbabilityStatus>(StringComparer.Ordinal);
            foreach (var key in active.Keys.Concat(saved.Keys).Distinct(StringComparer.Ordinal))
            {
                var applied = active.GetValueOrDefault(key);
                var pending = saved.GetValueOrDefault(key);
                var changed = !ReferenceEquals(applied, pending) &&
                    !(applied?.Weights ?? DefaultWeights(key)).AsSpan().SequenceEqual(pending?.Weights ?? DefaultWeights(key));
                edited.Add(key, new(applied is not null, changed));
            }
            return edited;
        }
    }

    public string? Update(string key, string editVersion, int[]? weights)
    {
        lock (gate)
        {
            if (!pools.TryGetValue(key, out var pool)) return "未找到这个奖励池。";
            if (!string.Equals(View(pool).EditVersion, editVersion, StringComparison.Ordinal))
                return "这个奖励池已有其他修改，请刷新后重试。";
            if (weights is not null && !ValidWeights(pool, weights))
                return pool.Independent
                    ? $"请填写每项 {pool.MinimumWeight} 到 {pool.Scale} 的整数权重。"
                    : $"请填写每项 {pool.MinimumWeight} 到 {pool.Scale} 的整数权重，总和须等于 {pool.Scale}。";
            var updated = new Dictionary<string, Override>(saved, StringComparer.Ordinal);
            if (weights is null || weights.SequenceEqual(pool.Default.Select(row => row.Weight)))
                updated.Remove(pool.Key);
            else
                updated[pool.Key] = new(pool.BaselineRevision, [.. weights]);
            if (updated.Count == 0 && saved.Count == 0) return null;
            Write(updated);
            saved = updated;
            return null;
        }
    }

    private RewardProbabilityView View(RewardProbabilityPool pool)
    {
        active.TryGetValue(pool.Key, out var applied);
        saved.TryGetValue(pool.Key, out var pending);
        var original = pool.Default.Select(row => row.Weight).ToArray();
        return new(pool, Array.AsReadOnly(applied?.Weights ?? original), Array.AsReadOnly(pending?.Weights ?? original),
            applied is not null, pending is not null, Digest(new { pool.Key, pool.BaselineRevision, pending }));
    }

    private IReadOnlyList<RewardProbabilityPool> SortedPools() =>
        Array.AsReadOnly(pools.Values.OrderBy(pool => pool.Group, StringComparer.Ordinal).ThenBy(pool => pool.Id)
            .ThenBy(pool => pool.Key, StringComparer.Ordinal).ToArray());

    private int[] DefaultWeights(string key) => pools[key].Default.Select(row => row.Weight).ToArray();

    private Dictionary<string, Override> Read()
    {
        try
        {
            using var input = File.OpenRead(path);
            var data = JsonSerializer.Deserialize<Settings>(input, FileFormat);
            if (data is null || data.SchemaVersion != Schema || data.ClientVersion != clientVersion ||
                !string.Equals(data.BundleSha256, bundleSha256, StringComparison.OrdinalIgnoreCase) ||
                data.Pools is null || data.Pools.Any(entry => entry.Value?.Weights is null || entry.Value.BaselineRevision is null))
                throw new InvalidDataException($"{FileName}: schema, client version, source digest or pool format is invalid.");
            return new(data.Pools, StringComparer.Ordinal);
        }
        catch (FileNotFoundException) { return new(StringComparer.Ordinal); }
        catch (DirectoryNotFoundException) { return new(StringComparer.Ordinal); }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{FileName} {error.Path} line {error.LineNumber}: {error.Message}", error);
        }
    }

    private void Write(Dictionary<string, Override> updated)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var settings = new Settings(Schema, clientVersion, bundleSha256,
                    updated.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToDictionary());
                JsonSerializer.Serialize(output, settings, FileFormat);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static bool ValidWeights(RewardProbabilityPool pool, int[] weights) =>
        weights.Length == pool.Default.Count && weights.All(value => value >= pool.MinimumWeight && value <= pool.Scale) &&
        (pool.Independent || weights.Sum(value => (long)value) == pool.Scale);

    private static string Digest<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value))).ToLowerInvariant();

    private sealed record Override(string BaselineRevision, int[] Weights);
    private sealed record Settings(int SchemaVersion, string ClientVersion, string BundleSha256, Dictionary<string, Override> Pools);
}
