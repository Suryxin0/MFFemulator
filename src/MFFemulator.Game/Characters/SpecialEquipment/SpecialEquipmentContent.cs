using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record SpecialGearSlot(int GroupId, int Type);
public sealed record SpecialGearTemplate(int Id, int Grade, int Group, long Sell, SpecialGearSlot[] Options, int InnateSkill);
public sealed record SpecialGearOption(int Ability, int Skill, int Min, int Max, int Weight);
public sealed record SpecialGearMix(int Type, int Grade, int MaxPoint, int MaterialPoint, long EnhanceCoin,
    int RerollType, int RerollQty, bool Premium, long RerollCoin, long Unequip);
public sealed record SpecialGearAwaken(int First, int Repeat, int Chance);
public sealed record SpecialGearConversion(long Cost, int Id, int Qty);

public sealed record SpecialEquipmentContent(int SchemaVersion, string SourceVersion, string BundleSha256,
    Dictionary<int, SpecialGearTemplate> Items, Dictionary<int, SpecialGearOption[]> Options, SpecialGearMix[] Rules,
    Dictionary<int, SpecialGearAwaken> Awaken, Dictionary<int, SpecialGearConversion> Convert, int OrdinaryGroup, int MaxOrdinaryGrade,
    int CoreItem, int ConfirmationMax, long SecondSlotCost, int TabStage, int[] TicketExcluded,
    Dictionary<int, int> Materials, Dictionary<int, long> MaterialSell, Dictionary<int, int> Tickets)
{
    internal const int OptionScale = 10000;
    public SpecialGearMix? Mix(int type, int grade) => Rules.SingleOrDefault(x => x.Type == type && x.Grade == grade);

    public static SpecialEquipmentContent Load(string path, ItemIndexContent index)
    {
        var content = JsonSerializer.Deserialize<SpecialEquipmentContent>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Special equipment content is empty.");
        var items = index.Items.ToDictionary(x => x.ItemId);
        if (content.SchemaVersion != 2 || content.SourceVersion != index.ClientVersion ||
            content.BundleSha256.Length != 64 || !content.BundleSha256.All(char.IsAsciiHexDigit) ||
            content.OrdinaryGroup <= 0 || content.MaxOrdinaryGrade < 2 ||
            content.Items.Values.Where(x => x.Group == content.OrdinaryGroup).Select(x => x.Grade).DefaultIfEmpty().Max() !=
                content.MaxOrdinaryGrade || content.ConfirmationMax <= 0 || content.SecondSlotCost < 0 || content.TabStage <= 0 ||
            items.GetValueOrDefault(content.CoreItem)?.ItemType != 126 ||
            !content.Items.Keys.ToHashSet().SetEquals(items.Values.Where(x => x.ItemType == 7).Select(x => x.ItemId)) ||
            content.Items.Any(x => x.Key != x.Value.Id || items[x.Key].MaxStack != 1 || x.Value.Grade < 0 ||
                x.Value.Sell < 0 || x.Value.Options.Any(s => s.Type is not (0 or 1) || s.GroupId < 0 ||
                    (s.GroupId == 0 ? s.Type != 0 : !content.Options.ContainsKey(s.GroupId)))) ||
            content.Options.Values.Any(x => x.Length == 0 || x.Sum(y => (long)y.Weight) != OptionScale ||
                x.Any(y => y.Weight < 0 || y.Min < 0 || y.Max < y.Min || y.Max == int.MaxValue ||
                    (y.Ability == 99999 ? y.Skill <= 0 || y.Min != 0 || y.Max != 0 : y.Skill != 0))) ||
            content.Rules.Select(x => (x.Type, x.Grade)).Distinct().Count() != content.Rules.Length ||
            content.Rules.Any(x => x.Type is not (7 or 9) || x.Grade < 0 || x.MaxPoint < 0 ||
                x.MaterialPoint < 0 || x.EnhanceCoin < 0 || x.RerollCoin < 0 || x.Unequip < 0 || x.RerollQty < 0) ||
            content.Materials.Any(x => items.GetValueOrDefault(x.Key)?.ItemType != 9 || content.Mix(9, x.Value) is null ||
                !content.MaterialSell.TryGetValue(x.Value, out var price) || price < 0) ||
            content.Tickets.Any(x => x.Value is not (347 or 348 or 349) || items.GetValueOrDefault(x.Key)?.ItemType != x.Value) ||
            content.Convert.Any(x => x.Value.Cost < 0 || x.Value.Qty <= 0 || !content.Materials.ContainsKey(x.Value.Id)) ||
            content.Awaken.Any(x => x.Key <= 0 || x.Value.First <= 0 || x.Value.Repeat <= 0 || x.Value.Chance is < 0 or > OptionScale))
            throw new InvalidDataException("Special equipment rules do not match the content index.");
        return content;
    }
}
