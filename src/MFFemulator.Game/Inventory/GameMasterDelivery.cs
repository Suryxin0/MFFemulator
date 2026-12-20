using System.Text.Json;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Inventory;

// Grant only through a domain that can construct the instance or resolve the attachment.
public enum GrantRoute { None, Stack, Instance, Supply, Selector, Package, Mail }

public sealed class GameMasterDelivery(IGameMasterStore store, ItemIndexContent index,
    RewardInventory inventory, MailboxService mailbox, ItemPackageContent packages,
    ArtifactContent artifacts, SpecialEquipmentContent gear, ComicCardContent cards, Iso8Content stones)
{
    public const int MaximumSeparateCopies = 1_000;
    private readonly Dictionary<int, ItemDefinition> items = index.Items.ToDictionary(i => i.ItemId);

    public GrantRoute Route(ItemDefinition item)
    {
        if (item.ItemType == 307) return mailbox.SupportsSelector(item.UseValue) ? GrantRoute.Selector : GrantRoute.None;
        if (item.ItemType == 300)
            return packages.NonInventoryDraws.GetValueOrDefault(item.ItemId)?.DeliverContents != true &&
                mailbox.SupportsRandomPool(item.UseValue) ? GrantRoute.Supply : GrantRoute.None;
        if (item.ItemType is >= 400 and <= 403)
            return packages.Packages.GetValueOrDefault(item.UseValue) is { Length: > 0 } contents &&
                contents.All(reward => mailbox.SupportsPurchasedPackageReward(reward, item.UseValue))
                ? GrantRoute.Package : GrantRoute.None;
        if (item.AdminStackGrantSupported && item.MaxStack > 0)
            return mailbox.SupportsNormalItem(item.ItemId) ? GrantRoute.Mail : GrantRoute.Stack;
        if (Iso8Service.IsIso8(item.ItemType) && stones.Item(item.ItemId) is null ||
            item.ItemType == ArtifactService.ItemType && !artifacts.Items.ContainsKey(item.ItemId) ||
            item.ItemType == SpecialEquipmentService.InventoryType && !gear.Items.ContainsKey(item.ItemId) ||
            item.ItemType == ComicCardService.ItemType && !cards.Items.ContainsKey(item.ItemId)) return GrantRoute.None;
        if (item.MaxStack != 1 || !inventory.CanAdd(item.ItemId)) return GrantRoute.None;
        return mailbox.SupportsNormalItem(item.ItemId) ? GrantRoute.Mail : GrantRoute.Instance;
    }

    public Task<GrantRoute> GrantAsync(long accountId, int generation, int itemId, CancellationToken token = default) =>
        GrantAsync(accountId, generation, itemId, 1, token);

    public Task<GrantRoute> GrantAsync(long accountId, int generation, int itemId, int quantity, CancellationToken token = default)
    {
        if (!items.TryGetValue(itemId, out var item)) throw new ArgumentException("目录中没有该物品。");
        var route = Route(item);
        if (quantity <= 0) throw new ArgumentException("发放数量必须是正整数。");
        var separate = route is GrantRoute.Supply or GrantRoute.Selector or GrantRoute.Package or GrantRoute.Instance ||
            route == GrantRoute.Mail && item.MaxStack == 1;
        if (separate && quantity > MaximumSeparateCopies)
            throw new ArgumentException($"每次最多发放 {MaximumSeparateCopies} 份。请分批发送。");
        return store.ExecuteManagementAsync(accountId, "gm.domain.grant", (account, now) =>
        {
            if (account.Generation != generation) throw new ArgumentException("目标账号代次已变化，请刷新管理页。");
            long reference = route switch
            {
                GrantRoute.Mail => mailbox.QueueNormal(account, 1, now, int.MaxValue, new MailReward(100, itemId, quantity)),
                GrantRoute.Supply => mailbox.QueueCopies(account, now, new MailReward(300, item.UseValue, 1), quantity),
                GrantRoute.Selector => mailbox.QueueCopies(account, now, new MailReward(307, item.UseValue, 1), quantity),
                GrantRoute.Package => mailbox.QueueCopies(account, now, new MailReward(103, item.UseValue, 1), quantity,
                    packages.Packages[item.UseValue]),
                GrantRoute.Instance => inventory.GrantFixed(account, 100, itemId, quantity)[0].InstanceId,
                _ => throw new ArgumentException("该物品不适用独立发放。"),
            };
            return new GameMasterMutation<GrantRoute>(route, JsonSerializer.Serialize(new
                { generation, itemId, route = route.ToString(), reference, quantity }));
        }, token);
    }
}
