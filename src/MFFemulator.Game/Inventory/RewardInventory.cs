using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Inventory;

public sealed class RewardInventory(ItemIndexContent inventory, Iso8Service iso8, SpecialEquipmentService special,
    ArtifactService artifacts, ComicCardService cards)
{
    private readonly Dictionary<int, ItemDefinition> definitions = inventory.Items.ToDictionary(x => x.ItemId);

    internal bool CanAdd(int itemId) => definitions.TryGetValue(itemId, out var item) &&
        (item.AdminStackGrantSupported || item.ItemType is 122 or 602 or SpecialEquipmentService.InventoryType
            or ArtifactService.ItemType or ComicCardService.ItemType || Iso8Service.IsIso8(item.ItemType));

    internal IReadOnlyList<AccountItem> Add(Account account, int itemId, int quantity)
    {
        var item = definitions[itemId];
        var (level, option) = item.ItemType switch
        {
            SpecialEquipmentService.InventoryType => (0, special.GenerateOptions(item.ItemId)),
            ArtifactService.ItemType => (0, artifacts.GenerateOptions(item.ItemId)),
            ComicCardService.ItemType => cards.GenerateRewardOptions(item.ItemId),
            var type when Iso8Service.IsIso8(type) => (0, iso8.GenerateRewardOptions(item.ItemId)),
            122 or 602 => (0, ""),
            _ when item.AdminStackGrantSupported => (0, ""),
            _ => throw new InvalidDataException("No generator for this reward item."),
        };
        var added = InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack, quantity);
        if (option.Length == 0) return added;
        foreach (var row in added)
        {
            var details = JsonNode.Parse(row.DetailsJson)!.AsObject();
            details["enLv"] = level;
            details["opt"] = option;
            row.DetailsJson = details.ToJsonString();
        }
        return added;
    }
}
