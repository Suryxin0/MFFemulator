using System.Text.Json;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Inventory;

// Grant only through a domain that can construct the instance or resolve the attachment.
public enum GrantRoute { None, Stack, Instance, Supply, Selector }

public sealed class GameMasterDelivery(IGameMasterStore store, ItemIndexContent index,
    RewardInventory inventory, MailboxService mailbox, ItemPackageContent packages,
    ArtifactContent artifacts, SpecialEquipmentContent gear, ComicCardContent cards, Iso8Content stones)
{
    private readonly Dictionary<int, ItemDefinition> items = index.Items.ToDictionary(i => i.ItemId);

    public GrantRoute Route(ItemDefinition item)
    {
        if (item.ItemType == 307) return mailbox.SupportsSelector(item.UseValue) ? GrantRoute.Selector : GrantRoute.None;
        if (item.ItemType == 300)
            return packages.NonInventoryDraws.GetValueOrDefault(item.ItemId)?.DeliverContents != true &&
                mailbox.SupportsRandomPool(item.UseValue) ? GrantRoute.Supply : GrantRoute.None;
        if (item.AdminStackGrantSupported && item.MaxStack > 0) return GrantRoute.Stack;
        if (Iso8Service.IsIso8(item.ItemType) && stones.Item(item.ItemId) is null ||
            item.ItemType == ArtifactService.ItemType && !artifacts.Items.ContainsKey(item.ItemId) ||
            item.ItemType == SpecialEquipmentService.InventoryType && !gear.Items.ContainsKey(item.ItemId) ||
            item.ItemType == ComicCardService.ItemType && !cards.Items.ContainsKey(item.ItemId)) return GrantRoute.None;
        return item.MaxStack == 1 && inventory.CanAdd(item.ItemId) ? GrantRoute.Instance : GrantRoute.None;
    }

    public Task<GrantRoute> GrantAsync(long accountId, int generation, int itemId, CancellationToken token = default)
    {
        if (!items.TryGetValue(itemId, out var item)) throw new ArgumentException("目录中没有该物品。");
        var route = Route(item);
        return store.ExecuteManagementAsync(accountId, "gm.domain.grant", (account, now) =>
        {
            if (account.Generation != generation) throw new ArgumentException("目标账号代次已变化，请刷新管理页。");
            long reference = route switch
            {
                GrantRoute.Supply => mailbox.QueueRandom(account, 1, now, int.MaxValue, item.UseValue),
                GrantRoute.Selector => mailbox.QueueSelector(account, item.UseValue, now),
                GrantRoute.Instance => inventory.GrantFixed(account, 100, itemId, 1).Single().InstanceId,
                _ => throw new ArgumentException("该物品不适用独立发放。"),
            };
            return new GameMasterMutation<GrantRoute>(route, JsonSerializer.Serialize(new
                { generation, itemId, route = route.ToString(), reference, quantity = 1 }));
        }, token);
    }
}
