using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record AgentMaterial(int ItemType, int ItemGrade, int Exp, int Cost);
public sealed record AgentAbility(int Id, int AbilityId, int AddParam, int MaxLv);
public sealed record AgentContent(int SchemaVersion, string BundleSha256, int TokenItemId, int ResetGold,
    AgentMaterial[] EnchantMaterials, long[] EnchantThresholds, Dictionary<int, AgentAbility> Abilities)
{
    public static AgentContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<AgentContent>(zip, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Agent catalog is empty.");
        if (data.SchemaVersion != 1 || !string.Equals(data.BundleSha256, items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            !items.Items.Any(x => x.ItemId == data.TokenItemId && x.ItemType == 121) || data.ResetGold < 0 ||
            data.EnchantThresholds.Length == 0 || data.EnchantThresholds[0] <= 0 ||
            data.EnchantThresholds.Zip(data.EnchantThresholds.Skip(1)).Any(x => x.First >= x.Second) ||
            data.EnchantMaterials.Any(x => x.Exp <= 0 || x.Cost < 0) ||
            data.Abilities.Any(x => x.Key != x.Value.AbilityId))
            throw new InvalidDataException("Agent catalog does not match the active content.");
        return data;
    }

    public int EnchantLevel(long exp)
    {
        var level = Array.BinarySearch(EnchantThresholds, exp);
        return Math.Min(level < 0 ? ~level : level + 1, EnchantThresholds.Length - 1);
    }
}
