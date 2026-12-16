using System.Text.Json;

namespace MFFemulator.Game.Characters;

public sealed record EquipmentContent(string SourceVersion, string BundleSha256, int OptionBatchCount,
    IReadOnlyDictionary<int, EquipmentDefinition> Equipment,
    IReadOnlyDictionary<int, EquipmentTransition> Transitions,
    IReadOnlyDictionary<string, EquipmentPoints> Points,
    IReadOnlyDictionary<int, IReadOnlyList<EquipmentOption>> Options)
{
    public static EquipmentContent Load(string path) => JsonSerializer.Deserialize<EquipmentContent>(
        File.ReadAllText(path), JsonSerializerOptions.Web) ?? throw new InvalidDataException("Equipment content is empty.");
}

public sealed record EquipmentDefinition(int Id, int Group, int Slot, int Rank, int Level,
    int OptionGroup, long OptionChangePrice, int UnlockUruSlot);
public sealed record EquipmentTransition(int Target, string Mode, long Coin, long Cash,
    IReadOnlyList<EquipmentMaterial> Materials, string? PointKey);
public sealed record EquipmentMaterial(int Id, int Type, long Quantity);
public sealed record EquipmentPoints(int Maximum, IReadOnlyList<EquipmentOutcome> Outcomes);
public sealed record EquipmentOutcome(int Weight, int Points);
public sealed record EquipmentOption(int Type, int Minimum, int Maximum, int Weight);
