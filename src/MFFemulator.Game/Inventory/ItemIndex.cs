using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MFFemulator.Game.Inventory;

public sealed record ItemIndexContent(
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("client_version")] string ClientVersion, ItemIndexSource Source,
    IReadOnlyList<ItemDefinition> Items,
    [property: JsonPropertyName("type_rows")] IReadOnlyList<ItemTypeDefinition> TypeRows)
{
    public IReadOnlyList<string> Categories => Items.Select(x => x.Category)
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    public static ItemIndexContent Load(string path)
    {
        using var file = File.OpenRead(path);
        using Stream source = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(file, CompressionMode.Decompress)
            : file;
        var index = JsonSerializer.Deserialize<ItemIndexContent>(source, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Item index is empty.");
        if (index.Items.Count == 0) throw new InvalidDataException($"{path}: items is empty.");
        var duplicate = index.Items.GroupBy(x => x.ItemId).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidDataException($"{path}: duplicate item_id {duplicate.Key}, item_type {string.Join(",", duplicate.Select(x => x.ItemType))}.");
        return index;
    }

    public int[] UnknownDefinitions(IEnumerable<(int ItemId, int ItemType)> inventory)
    {
        var types = Items.ToDictionary(i => i.ItemId, i => i.ItemType);
        return inventory.Where(row => !types.TryGetValue(row.ItemId, out var type) || row.ItemType != type)
            .Select(row => row.ItemId).Distinct().Order().ToArray();
    }

    public IReadOnlyList<ItemDefinition> Search(string? query, string? category, int take = 100) =>
        Matches(query, category).Take(Math.Clamp(take, 1, 500)).ToArray();

    public IEnumerable<ItemDefinition> Matches(string? query, string? category)
    {
        var normalized = query?.Trim();
        var byType = normalized?.StartsWith("type:", StringComparison.OrdinalIgnoreCase) == true;
        return Items.Where(item => string.IsNullOrEmpty(category)
                || string.Equals(item.Category, category, StringComparison.OrdinalIgnoreCase))
            .Where(item => byType ? item.ItemType.ToString() == normalized![5..].Trim() : string.IsNullOrEmpty(normalized)
                || item.ItemId.ToString().Contains(normalized, StringComparison.OrdinalIgnoreCase)
                || item.NameZh.Contains(normalized, StringComparison.OrdinalIgnoreCase)
                || item.TypeName.Contains(normalized, StringComparison.OrdinalIgnoreCase)
                || item.TypeAliases.Contains(normalized, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.ItemId.ToString() == normalized).ThenBy(x => x.ItemId);
    }
}

public sealed record ItemIndexSource(
    [property: JsonPropertyName("item_asset")] string ItemAsset,
    [property: JsonPropertyName("package_asset")] string PackageAsset,
    [property: JsonPropertyName("text_bundle_path")] string TextBundlePath,
    [property: JsonPropertyName("bundle_sha256")] string BundleSha256,
    [property: JsonPropertyName("localization_asset")] string LocalizationAsset,
    [property: JsonPropertyName("localization_bundle_path")] string LocalizationBundlePath,
    [property: JsonPropertyName("localization_bundle_sha256")] string LocalizationBundleSha256,
    [property: JsonPropertyName("string_asset")] string StringAsset,
    [property: JsonPropertyName("item_type_enum_source")] string ItemTypeEnumSource,
    [property: JsonPropertyName("item_type_enum_sha256")] string ItemTypeEnumSha256,
    [property: JsonPropertyName("legacy_reference_path")] string LegacyReferencePath,
    [property: JsonPropertyName("field_semantics_reference_version")] string FieldSemanticsReferenceVersion);

public sealed record ItemDefinition(
    [property: JsonPropertyName("item_id")] int ItemId,
    [property: JsonPropertyName("name_zh")] string NameZh,
    [property: JsonPropertyName("name_source_key")] string NameSourceKey,
    [property: JsonPropertyName("description_zh")] string DescriptionZh,
    [property: JsonPropertyName("item_type")] int ItemType,
    [property: JsonPropertyName("type_name")] string TypeName,
    [property: JsonPropertyName("type_aliases")] string TypeAliases,
    string Category,
    int Grade,
    [property: JsonPropertyName("storage_semantics")] string StorageSemantics,
    [property: JsonPropertyName("max_stack")] int MaxStack,
    [property: JsonPropertyName("stack_semantics")] string StackSemantics,
    [property: JsonPropertyName("admin_stack_grant_supported")] bool AdminStackGrantSupported,
    [property: JsonPropertyName("admin_grant_mode")] string AdminGrantMode,
    [property: JsonPropertyName("grade_semantics")] string GradeSemantics,
    [property: JsonPropertyName("use_value")] int UseValue,
    [property: JsonPropertyName("use_value_semantics")] string UseValueSemantics,
    [property: JsonPropertyName("backend_status_12_2_reference")] string LegacyBackendStatus);

public sealed record ItemTypeDefinition(
    [property: JsonPropertyName("item_type")] int ItemType,
    [property: JsonPropertyName("type_name")] string TypeName,
    string Category,
    [property: JsonPropertyName("item_count")] int ItemCount,
    [property: JsonPropertyName("backend_status_12_2_reference")] string LegacyBackendStatus);
