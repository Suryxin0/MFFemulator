using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public abstract record CraftingAction;
public sealed record CraftItem(int Recipe, int Count, int MaterialGroup, bool UseCrystals,
    IReadOnlyList<CraftingSelection> Materials) : CraftingAction;
public sealed record UpgradeCraftingMachine(int Machine, IReadOnlyList<long> Materials) : CraftingAction;
public sealed record CraftingSelection(long Serial, int Slot, int Quantity);
public sealed record CraftingCount(int Recipe, int Count, long ResetAt);
public sealed record CraftingMachine(int Level, IReadOnlyList<CraftingCount> Counts);
public sealed record CraftingOutcome(int Result, int Type, int Value, int Quantity);
public sealed record CraftingResult(CraftingMachine Machine, IReadOnlyList<AccountItem> Items,
    IReadOnlyList<CraftingOutcome>? History = null, bool SentSelector = false);

public sealed class CraftingService(IHeroGrowthAccountStore accounts, CraftingContent content, ItemIndexContent items,
    HeroGrowthContent growth, RewardInventory rewards, MailboxService mailbox, Func<int, int>? random = null)
{
    private const string Field = "craftingMachine";
    // ShieldLabExchangeItemHandler splits a selection into packets of ten.
    private const int PacketCount = 10;
    private readonly Dictionary<int, ItemDefinition> definitions = items.Items.ToDictionary(x => x.ItemId);
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;

    public CraftingMachine Read(Account account, long now) => Project(ReadState(account), now);

    public Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint, CraftingAction action,
        Func<Account, CraftingResult, long, JsonObject> project, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, ct) =>
        {
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            var key = $"crafting:{operation}:{digest}";
            if (await receipts.FindAsync(key, ct) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            var state = ReadState(account);
            var result = action switch
            {
                CraftItem craft => Craft(account, state, craft, now),
                UpgradeCraftingMachine upgrade => Upgrade(account, state, upgrade, now),
                _ => null,
            };
            if (result is null) return null;
            AccountProgressFragments.Save(account, Field, state);
            var response = project(account, result, now);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    private CraftingResult? Craft(Account account, JsonObject state, CraftItem request, long now)
    {
        var machine = Project(state, now);
        if (!content.Recipes.TryGetValue(request.Recipe, out var recipe) || request.Count is < 1 or > PacketCount ||
            machine.Level < recipe.UnlockLevel || !Unlocked(account, recipe)) return null;
        var previous = machine.Counts.SingleOrDefault(x => x.Recipe == request.Recipe);
        var used = previous?.Count ?? 0;
        var limit = request.UseCrystals ? recipe.LimitCountCash : recipe.LimitCount;
        if (request.UseCrystals && recipe.CostCash <= 0 ||
            limit > 0 && (used >= limit || recipe.ResetType != 4 && request.Count > limit - used)) return null;
        var plan = PlanMaterials(account, recipe, request);
        if (plan is null) return null;

        var history = new List<CraftingOutcome>();
        var successCount = 0;
        for (var i = 0; i < request.Count; i++)
        {
            var outcome = Roll(recipe, content.Levels[machine.Level]);
            history.Add(outcome);
            if (outcome.Result != 0) successCount++;
            if (recipe.ResetType == 4 && limit > 0 && successCount == limit - used) break;
        }
        if (history.Any(x => x.Type == 307 && !mailbox.SupportsCraftingSelector(x.Value))) return null;
        if (request.UseCrystals)
        {
            if (!CurrencyChanges.TrySpendCrystals(account, checked(recipe.CostCash * history.Count))) return null;
        }
        else CurrencyChanges.Spend(account, "gcoin", checked(recipe.CostGold * history.Count));

        var changes = new Dictionary<long, AccountItem>();
        foreach (var selections in plan.GroupBy(x => x.Slot))
        {
            var remaining = checked((long)selections.First().PerAttempt * history.Count);
            foreach (var selection in selections)
            {
                var consumed = Math.Min(remaining, selection.Quantity);
                if (consumed == 0) break;
                InventoryChanges.Consume(account, selection.Item, consumed);
                changes[selection.Item.InstanceId] = selection.Item;
                remaining -= consumed;
            }
        }
        var sentSelector = false;
        foreach (var outcome in history)
        {
            if (outcome.Type == 307)
            {
                for (var i = 0; i < outcome.Quantity; i++)
                    mailbox.QueueCraftingSelector(account, outcome.Value, now);
                sentSelector = true;
            }
            else if (outcome.Type == 100 && outcome.Value == 1)
                CurrencyChanges.Add(account, "gcoin", outcome.Quantity);
            else if (outcome.Type == 100)
            {
                var single = definitions[outcome.Value].MaxStack == 1;
                for (var i = 0; i < (single ? outcome.Quantity : 1); i++)
                    foreach (var item in rewards.Add(account, outcome.Value, single ? 1 : outcome.Quantity))
                        changes[item.InstanceId] = item;
            }
        }
        if (recipe.LimitCount > 0 || recipe.LimitCountCash > 0)
            SaveCount(state, recipe, used + (recipe.ResetType == 4 ? successCount : history.Count), now);
        return new(Project(state, now), changes.Values.ToArray(), history, sentSelector);
    }

    private static List<MaterialUse>? PlanMaterials(Account account, CraftingRecipe recipe, CraftItem request)
    {
        if (request.UseCrystals) return [];
        if (!recipe.Materials.TryGetValue(request.MaterialGroup, out var group)) return null;
        var bySlot = group.ToDictionary(x => x.Slot);
        var owned = account.Items.ToDictionary(x => x.InstanceId);
        var plan = new List<MaterialUse>();
        foreach (var selection in request.Materials)
        {
            if (selection.Quantity <= 0 || !bySlot.TryGetValue(selection.Slot, out var material) ||
                !owned.TryGetValue(selection.Serial, out var item) || !material.ItemIds.Contains(item.ItemId) ||
                material.NeedsSelection && (int?)JsonNode.Parse(item.DetailsJson)?["wear"] == 1) return null;
            plan.Add(new(selection.Slot, item, selection.Quantity, material.Quantity));
        }
        if (plan.GroupBy(x => x.Item).Any(g => g.Sum(x => (long)x.Quantity) > g.Key.Quantity) ||
            group.Any(x => plan.Where(m => m.Slot == x.Slot).Sum(m => (long)m.Quantity) != (long)x.Quantity * request.Count))
            return null;
        return plan;
    }

    private CraftingResult? Upgrade(Account account, JsonObject state, UpgradeCraftingMachine request, long now)
    {
        var level = ((int?)state["level"] ?? 1) + 1;
        if (request.Machine != content.MachineId || !content.Levels.TryGetValue(level, out var rule) ||
            ShieldLevel(account) < rule.ReqShieldLevel) return null;
        var selected = GrowthMaterials.SelectMaterials(account, request.Materials,
            rule.Materials.Select(x => new EquipmentMaterial(x.ItemId, definitions[x.ItemId].ItemType, x.Quantity)));
        if (selected is null) return null;
        CurrencyChanges.Spend(account, "gcoin", rule.ReqGold);
        foreach (var (item, amount) in selected)
            InventoryChanges.Consume(account, item, amount);
        state["level"] = level;
        return new(Project(state, now), selected.Select(x => x.Item).ToArray());
    }

    private CraftingOutcome Roll(CraftingRecipe recipe, CraftingLevel level)
    {
        var jackpot = recipe.JackpotProb == 0 ? 0 : Math.Min(10_000, recipe.JackpotProb + level.JackpotBonus);
        var roll = draw(10_000);
        if (roll < jackpot)
            return Resolve(2, recipe.JackpotRewardType, recipe.JackpotRewardValue, recipe.JackpotRewardQty);
        if (roll < jackpot + recipe.SuccProb)
            return Resolve(1, recipe.RewardType, recipe.RewardValue, recipe.RewardQty);
        return new(0, 0, 0, 0);
    }

    private CraftingOutcome Resolve(int result, int type, int value, int quantity)
    {
        if (type != 300) return new(result, type, value, quantity);
        var pick = draw(1_000_000);
        foreach (var entry in content.Pools[value])
        {
            pick -= entry.Weight;
            if (pick < 0) return new(result, 100, entry.ItemId, checked(quantity * entry.Quantity));
        }
        throw new InvalidDataException("Crafting pool could not resolve an item.");
    }

    private bool Unlocked(Account account, CraftingRecipe recipe) => recipe.UnlockType switch
    {
        0 => true,
        1 => ShieldLevel(account) >= recipe.UnlockValue,
        2 => (int?)HeroAgentGrowth.Snapshot(account, growth)["aglv"] >= recipe.UnlockValue,
        _ => throw new InvalidDataException("Unknown crafting recipe unlock type."),
    };

    private static int ShieldLevel(Account account) =>
        (int?)AccountProgressFragments.Read(account, "accountInfo")?["sLv"] ?? 1;

    private static JsonObject ReadState(Account account) =>
        AccountProgressFragments.Read(account, Field)?.AsObject() ?? new JsonObject();

    private static CraftingMachine Project(JsonObject state, long now) =>
        new((int?)state["level"] ?? 1, (state["counts"] as JsonObject ?? [])
            .Where(pair => int.TryParse(pair.Key, CultureInfo.InvariantCulture, out _) && pair.Value is JsonObject)
            .Select(pair => (Id: int.Parse(pair.Key, CultureInfo.InvariantCulture), Row: pair.Value!.AsObject()))
            .Select(x => new CraftingCount(x.Id, (int?)x.Row["count"] ?? 0, (long?)x.Row["resetAt"] ?? 0))
            .Where(x => x.Count > 0 && (x.ResetAt == 0 || x.ResetAt > now)).ToArray());

    private static void SaveCount(JsonObject state, CraftingRecipe recipe, int count, long now)
    {
        if (count == 0) return;
        var counts = state["counts"]?.AsObject();
        if (counts is null)
        {
            counts = new JsonObject();
            state["counts"] = counts;
        }
        var key = recipe.ExchangeId.ToString(CultureInfo.InvariantCulture);
        var row = counts[key]?.AsObject() ?? new JsonObject();
        row["count"] = count;
        row["resetAt"] = recipe.ResetType == 1 ? EmblemService.NextReset(now) : 0L;
        counts[key] ??= row;
    }

    private sealed record MaterialUse(int Slot, AccountItem Item, int Quantity, int PerAttempt);
}
