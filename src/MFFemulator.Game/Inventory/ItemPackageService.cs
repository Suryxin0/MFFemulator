using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Inventory;

public sealed record OpenItemPackage(long Serial, int ItemType, int Quantity);
public sealed record ItemPackageResult(AccountItem Consumed, IReadOnlyList<AccountItem> Changed,
    IReadOnlyList<ShopReward> Rewards);

public sealed class ItemPackageService(IHeroGrowthAccountStore accounts, RewardInventory inventory, Func<int, int>? random = null)
{
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;

    public Task<JsonObject?> OpenAsync(AccountSession session, string fingerprint, OpenItemPackage request,
        Func<Account, ItemPackageResult, long, JsonObject> project, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "item-package:UseItem:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (await receipts.FindAsync(key, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            var box = account.Items.SingleOrDefault(x => x.InstanceId == request.Serial && x.ItemType == request.ItemType);
            if (box is null || request.Quantity <= 0 || box.Quantity < request.Quantity ||
                inventory.ContainerRewards(box.ItemId) is not { } contents) return null;

            var rewards = contents.SelectMany(x => inventory.Resolve(x, request.Quantity, draw)).ToArray();
            InventoryChanges.Consume(account, box, request.Quantity);
            var changed = new Dictionary<long, AccountItem> { [box.InstanceId] = box };
            foreach (var reward in rewards)
                foreach (var item in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
                    changed[item.InstanceId] = item;
            var reply = project(account, new(box, changed.Values.ToArray(), rewards), now);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = reply.ToJsonString() });
            return reply;
        }, cancellationToken);
}
