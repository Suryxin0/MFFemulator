using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed class EmblemRewardInventory(ItemIndexContent inventory, Iso8Service iso8, SpecialEquipmentService special,
    ArtifactService artifacts, ComicCardService cards)
{
    private readonly Dictionary<int, ItemDefinition> definitions = inventory.Items.ToDictionary(x => x.ItemId);

    internal IReadOnlyList<AccountItem> Add(Account account, EmblemPoolItem reward)
    {
        var item = definitions[reward.ItemId];
        if (item.ItemType == 122)
            return InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack, reward.Qty);
        var (level, option) = item.ItemType switch
        {
            SpecialEquipmentService.InventoryType => (0, special.GenerateOptions(item.ItemId)),
            ArtifactService.ItemType => (0, artifacts.GenerateOptions(item.ItemId)),
            ComicCardService.ItemType => cards.GenerateRewardOptions(item.ItemId),
            var type when Iso8Service.IsIso8(type) => (0, iso8.GenerateRewardOptions(item.ItemId)),
            _ => throw new InvalidDataException("No generator for this emblem reward item."),
        };
        var added = InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack, reward.Qty);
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
