using System.Text.Json;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Inventory;

public sealed class GameMasterService(IGameMasterStore store, ItemIndexContent index)
{
    public ItemIndexContent Index => index;

    public Task<GameMasterAccountState?> ReadAccountAsync(long accountId, CancellationToken cancellationToken = default) =>
        store.ReadGameMasterStateAsync(accountId, cancellationToken);

    public Task AdjustItemAsync(long accountId, int itemId, long delta, CancellationToken cancellationToken = default,
        int? generation = null)
    {
        if (delta == 0 || delta is < int.MinValue or > int.MaxValue)
            throw new ArgumentException("物品调整数量必须是非零的 32 位整数。", nameof(delta));
        var definition = index.Items.SingleOrDefault(x => x.ItemId == itemId)
            ?? throw new KeyNotFoundException($"{index.ClientVersion}物品目录中没有该 ID。");
        if (!definition.AdminStackGrantSupported || definition.MaxStack < 1)
            throw new ArgumentException($"该物品暂不支持普通堆叠管理：{definition.AdminGrantMode}", nameof(itemId));

        return store.ExecuteManagementAsync(accountId, "gm.inventory.adjust", (account, _) =>
        {
            if (generation.HasValue && generation != account.Generation)
                throw new ArgumentException("目标账号代次已变化，请刷新管理页。");
            var existing = account.Items.Where(x => x.ItemId == definition.ItemId
                    && x.ItemType == definition.ItemType)
                .ToArray();
            var before = existing.Sum(x => x.Quantity);
            var changed = new List<InventoryAmount>();
            if (delta > 0)
            {
                changed.AddRange(InventoryChanges.Add(account, definition.ItemId, definition.ItemType,
                        definition.MaxStack, (int)delta)
                    .Select(x => new InventoryAmount(x.InstanceId, x.Quantity)));
            }
            else
            {
                var needed = -delta;
                var stacks = existing.OrderBy(x => x.InstanceId).ToArray();
                if (stacks.Sum(x => x.Quantity) < needed)
                    throw new ArgumentException("账号现有该物品数量不足，未执行调整。", nameof(delta));
                foreach (var stack in stacks)
                {
                    var amount = Math.Min(needed, stack.Quantity);
                    changed.Add(InventoryChanges.Consume(account, stack, amount));
                    needed -= amount;
                    if (needed == 0) break;
                }
            }

            var details = JsonSerializer.Serialize(new
            {
                account.Generation,
                itemId,
                itemType = definition.ItemType,
                delta,
                before,
                after = checked(before + delta),
                changedStacks = changed
            });
            return new GameMasterMutation<bool>(true, details);
        }, cancellationToken);
    }

    public Task<long> AdjustBalanceAsync(long accountId, string resource, long delta,
        CancellationToken cancellationToken = default, int? generation = null)
    {
        if (delta == 0 || string.IsNullOrWhiteSpace(resource))
            throw new ArgumentException("请选择资源并输入非零调整量。", nameof(delta));
        return store.ExecuteManagementAsync(accountId, "gm.balance.adjust", (account, _) =>
        {
            if (generation.HasValue && generation != account.Generation)
                throw new ArgumentException("目标账号代次已变化，请刷新管理页。");
            var balance = account.Balances.SingleOrDefault(x => x.Resource == resource)
                ?? throw new ArgumentException("该账号没有此资源字段。", nameof(resource));
            var updated = checked(balance.Amount + delta);
            if (updated < 0) throw new ArgumentException("调整后余额不能小于 0。", nameof(delta));
            CurrencyChanges.Add(account, resource, delta);
            var details = JsonSerializer.Serialize(new { account.Generation, resource, delta, amount = updated });
            return new GameMasterMutation<long>(updated, details);
        }, cancellationToken);
    }
}
