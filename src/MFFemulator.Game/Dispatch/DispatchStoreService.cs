using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record DispatchStoreChange(JsonObject Store, IReadOnlyList<AccountItem> Granted,
    IReadOnlyList<InventoryAmount> Consumed, DispatchStoreGoods? Purchase = null, bool? UsedToken = null);

public sealed class DispatchStoreService(IAccountReceiptStore accounts, WarContent content, RewardInventory inventory,
    Func<int, int>? random = null, Func<int, bool>? listed = null)
{
    private const string Field = "dispatchStore";
    private const int GaugeUnits = 18;
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private readonly IReadOnlyDictionary<int, DispatchStoreGoods> goods =
        content.StoreGoods.SelectMany(pool => pool).ToDictionary(row => row.Id);

    public Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, int goodsId, long version,
        bool flag, string? fingerprint, Func<Account, DispatchStoreChange, long, JsonObject> project,
        CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : $"dispatch-store:{operation}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            var state = AccountProgressFragments.Read(account, Field)?.AsObject() ?? new JsonObject();
            var level = content.StoreLevels[(int?)state["machineLV"] ?? 1];
            Initialize(state, level, now);
            var changed = new List<InventoryAmount>();
            IReadOnlyList<AccountItem> granted = [];
            DispatchStoreGoods? purchase = null;
            bool? usedToken = null;
            if (operation == "buy")
            {
                var bought = state["purchaseList"]!.AsArray();
                if ((long?)state["storeVersion"] != version || !IsListed(goodsId) || !goods.TryGetValue(goodsId, out purchase) ||
                    purchase.Special != flag || bought.Any(row => (int?)row == goodsId) ||
                    (flag ? (int?)state["ssgi"] != goodsId : !state["storeItemList"]!.AsArray().Any(row => (int?)row == goodsId)) ||
                    !inventory.CanGrantFixed(100, purchase.Item)) return null;
                var price = flag && purchase.SpecialPrice > 0 ? purchase.SpecialPrice : purchase.Price;
                if (!TrySpend(account, purchase.PriceType, purchase.PriceItem, price, changed)) return null;
                granted = inventory.GrantFixed(account, 100, purchase.Item, purchase.Quantity);
                bought.Add(goodsId);
                if (flag)
                {
                    state["ssgs"] = 1;
                    state["gaugeUnits"] = 0;
                }
                else if (!IsListed((int)state["ssgi"]!) || (int?)state["ssgi"] == 0)
                {
                    // Each normal purchase is 1/6. Three normal purchases total exactly 50%.
                    var critical = draw(100);
                    var gain = content.StoreGaugeChances.First(outcome => (critical -= outcome.Weight) < 0).Units;
                    var units = Math.Min(GaugeUnits, ((int?)state["gaugeUnits"] ?? 0) + gain);
                    state["gaugeUnits"] = units;
                    if (units == GaugeUnits)
                    {
                        var eligible = content.StoreGoods[(level.Group, true)].Where(CanSell).ToList();
                        state["ssgi"] = eligible.Count == 0 ? 0 : Pick(eligible).Id;
                    }
                }
            }
            else if (operation == "refresh")
            {
                if (flag)
                {
                    var renew = (int)state["renew"]!;
                    if (renew <= 0 || !TrySpend(account, 100, level.Token, level.RenewalCost, changed)) return null;
                    state["renew"] = renew - 1;
                }
                else
                {
                    var free = (int)state["freeRenew"]!;
                    if (free <= 0) return null;
                    state["freeRenew"] = free - 1;
                }
                usedToken = flag;
                Rotate(state, level, now);
            }
            else if (operation == "upgrade")
            {
                if (!content.StoreLevels.TryGetValue(level.Level + 1, out var next) ||
                    ((int?)AccountProgressFragments.Read(account, "accountInfo")?["sLv"] ?? 0) < next.ShieldLevel ||
                    !TrySpend(account, 3, 0, next.Gold, changed)) return null;
                foreach (var material in next.Materials)
                    if (!TrySpend(account, material.Type, material.Value, material.Quantity, changed)) return null;
                level = next;
                state["machineLV"] = level.Level;
                Rotate(state, level, now);
            }
            AccountProgressFragments.Save(account, Field, state);
            var special = (int)state["ssgi"]!;
            var specialListed = IsListed(special);
            var view = new JsonObject
            {
                ["machineID"] = 4, ["machineLV"] = level.Level,
                ["sspg"] = ((long)(int)state["gaugeUnits"]! * content.StoreGaugeMaximum + GaugeUnits / 2) / GaugeUnits,
                ["ssgi"] = specialListed ? special : 0,
                ["ssgs"] = specialListed ? (int)state["ssgs"]! : 0,
                ["storeItemList"] = VisibleGoods(state["storeItemList"]!.AsArray()),
                ["purchaseList"] = VisibleGoods(state["purchaseList"]!.AsArray()),
                ["freeRenew"] = state["freeRenew"]!.DeepClone(), ["renew"] = state["renew"]!.DeepClone(),
                ["storeVersion"] = state["storeVersion"]!.DeepClone(),
            };
            var result = project(account, new(view, granted, changed, purchase, usedToken), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, cancellationToken);

    private void Initialize(JsonObject state, DispatchStoreLevel level, long now)
    {
        var day = ShopService.ResetDay(now);
        if ((long?)state["day"] != day)
        {
            state["day"] = day;
            state["freeRenew"] = level.FreeRenew;
            state["renew"] = level.RenewCount;
        }
        if ((long?)state["storeVersion"] is not { } expires || expires <= now)
            Rotate(state, level, now);
    }

    private void Rotate(JsonObject state, DispatchStoreLevel level, long now)
    {
        var eligible = content.StoreGoods[(level.Group, false)].Where(CanSell).ToList();
        var slots = new JsonArray();
        for (var index = 0; index < level.Slots && eligible.Count > 0; index++)
        {
            var pick = Pick(eligible);
            slots.Add(pick.Id);
            eligible.Remove(pick);
        }
        state["storeVersion"] = Math.Max(now + level.RenewTime, ((long?)state["storeVersion"] ?? 0) + 1);
        state["storeItemList"] = slots;
        state["purchaseList"] = new JsonArray();
        state["gaugeUnits"] = 0;
        state["ssgi"] = 0;
        state["ssgs"] = 0;
    }

    private DispatchStoreGoods Pick(List<DispatchStoreGoods> eligible)
    {
        var roll = draw(eligible.Sum(row => row.Weight));
        return eligible.First(row => (roll -= row.Weight) < 0);
    }

    private bool IsListed(int goodsId) => listed?.Invoke(goodsId) != false;

    private bool CanSell(DispatchStoreGoods row) => IsListed(row.Id) && inventory.CanGrantFixed(100, row.Item);

    private JsonArray VisibleGoods(JsonArray rows) => new(rows.Where(row => IsListed((int)row!))
        .Select(row => row!.DeepClone()).ToArray());

    private static bool TrySpend(Account account, int type, int item, int amount, List<InventoryAmount> changed)
    {
        if (amount == 0) return true;
        if (type == 4) return CurrencyChanges.TrySpendCrystals(account, amount);
        if (type == 3)
        {
            if (account.Balances.Single(row => row.Resource == "gcoin").Amount < amount) return false;
            CurrencyChanges.Spend(account, "gcoin", amount);
            return true;
        }
        if (type != 100) return false;
        var rows = account.Items.Where(row => row.ItemId == item).OrderBy(row => row.InstanceId).ToArray();
        if (rows.Sum(row => row.Quantity) < amount) return false;
        foreach (var row in rows)
        {
            if (amount == 0) break;
            var used = (int)Math.Min(row.Quantity, amount);
            changed.Add(InventoryChanges.Consume(account, row, used));
            amount -= used;
        }
        return true;
    }
}
