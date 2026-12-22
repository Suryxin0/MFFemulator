using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record HeroTypeMaterialRecipe(int Mode, int Category, int MaterialId, int Required, int ItemType,
    int ResultId, int Quantity, int MaxStack, long Gold);

public abstract record HeroTypeMaterialAction;
public sealed record ConvertHeroTypeMaterial(long Serial, int Count) : HeroTypeMaterialAction;
public sealed record AutoConvertHeroTypeMaterial(int Target, int Count, IReadOnlyDictionary<long, long> Materials)
    : HeroTypeMaterialAction;
public sealed record DisassembleHeroTypeMaterial(IReadOnlyDictionary<long, long> Materials) : HeroTypeMaterialAction;

public sealed record HeroTypeMaterialSpend(AccountItem Item, long Consumed);
public sealed record HeroTypeMaterialResult(IReadOnlyList<AccountItem> Granted, IReadOnlyList<HeroTypeMaterialSpend> Spent,
    int Produced);

public sealed partial class HeroTypeService
{
    private readonly Dictionary<int, HeroTypeMaterialRecipe> conversionFrom = content.MaterialRecipes
        .Where(row => row.Mode == 1).ToDictionary(row => row.MaterialId);
    private readonly Dictionary<int, HeroTypeMaterialRecipe> conversionTo = content.MaterialRecipes
        .Where(row => row.Mode == 1).ToDictionary(row => row.ResultId);
    private readonly Dictionary<int, HeroTypeMaterialRecipe> disassembly = content.MaterialRecipes
        .Where(row => row.Mode == 2).ToDictionary(row => row.MaterialId);

    public Task<JsonObject?> ProcessMaterialsAsync(AccountSession session, HeroTypeMaterialAction action,
        string operation, string? fingerprint, Func<Account, HeroTypeMaterialResult, long, JsonObject> project,
        CancellationToken cancellationToken) => accounts.ExecuteGrowthAsync<JsonObject>(session,
        async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : $"heroTypeMaterials:{operation}:" +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();

            var outcome = action switch
            {
                ConvertHeroTypeMaterial x => ConvertMaterial(account, x),
                AutoConvertHeroTypeMaterial x => AutoConvert(account, x),
                DisassembleHeroTypeMaterial x => Disassemble(account, x),
                _ => null,
            };
            if (outcome is null) return null;
            var reply = project(account, outcome, now);
            if (key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = reply.ToJsonString() });
            return reply;
        }, cancellationToken);

    private HeroTypeMaterialResult? ConvertMaterial(Account account, ConvertHeroTypeMaterial action)
    {
        if (action.Count <= 0 || account.Items.SingleOrDefault(x => x.InstanceId == action.Serial) is not { } source ||
            !conversionFrom.TryGetValue(source.ItemId, out var rule) || source.ItemType != rule.ItemType)
            return null;
        var required = (long)rule.Required * action.Count;
        if (source.Quantity < required) return null;

        InventoryChanges.Consume(account, source, required);
        var granted = Grant(account, rule, action.Count);
        CurrencyChanges.Spend(account, "gcoin", checked(rule.Gold * action.Count));
        return new(granted, [new(source, required)], action.Count);
    }

    private HeroTypeMaterialResult? AutoConvert(Account account, AutoConvertHeroTypeMaterial action)
    {
        if (action.Count <= 0 || !conversionTo.TryGetValue(action.Target, out var target) ||
            Select(account, action.Materials, conversionFrom) is not { } selected) return null;

        var supplied = selected.GroupBy(x => x.Item.ItemId)
            .ToDictionary(x => x.Key, x => x.Sum(row => row.Consumed));
        long price = 0;
        long production = action.Count;
        for (var item = target.ResultId; conversionTo.TryGetValue(item, out var rule); item = rule.MaterialId)
        {
            price = checked(price + production * rule.Gold);
            var required = checked(production * rule.Required);
            supplied.Remove(rule.MaterialId, out var provided);
            if (provided > required) return null;
            production = required - provided;
        }
        if (production != 0 || supplied.Count != 0) return null;

        Consume(account, selected);
        var granted = Grant(account, target, action.Count);
        CurrencyChanges.Spend(account, "gcoin", price);
        return new(granted, selected.OrderByDescending(x => x.Item.ItemId).ToArray(), action.Count);
    }

    private HeroTypeMaterialResult? Disassemble(Account account, DisassembleHeroTypeMaterial action)
    {
        if (Select(account, action.Materials, disassembly) is not { } selected) return null;
        var grouped = selected.GroupBy(x => disassembly[x.Item.ItemId].ResultId).Select(group => new
        {
            Recipe = disassembly[group.First().Item.ItemId],
            Quantity = checked((int)group.Sum(x => x.Consumed * disassembly[x.Item.ItemId].Quantity)),
        }).ToArray();
        var gold = selected.Sum(x => checked(x.Consumed * disassembly[x.Item.ItemId].Gold));

        Consume(account, selected);
        var granted = grouped.SelectMany(group => Grant(account, group.Recipe, group.Quantity)).ToArray();
        CurrencyChanges.Spend(account, "gcoin", gold);
        return new(granted, selected, 0);
    }

    private static List<HeroTypeMaterialSpend>? Select(Account account, IReadOnlyDictionary<long, long> materials,
        Dictionary<int, HeroTypeMaterialRecipe> recipes)
    {
        if (materials.Count == 0) return null;
        var items = account.Items.ToDictionary(item => item.InstanceId);
        var selected = new List<HeroTypeMaterialSpend>(materials.Count);
        foreach (var (serial, count) in materials)
        {
            if (count <= 0 || !items.TryGetValue(serial, out var item) || item.Quantity < count ||
                !recipes.TryGetValue(item.ItemId, out var recipe) || item.ItemType != recipe.ItemType) return null;
            selected.Add(new(item, count));
        }
        return selected;
    }

    private static IReadOnlyList<AccountItem> Grant(Account account, HeroTypeMaterialRecipe rule, int quantity) =>
        InventoryChanges.Add(account, rule.ResultId, rule.ItemType, rule.MaxStack, quantity);

    private static void Consume(Account account, IEnumerable<HeroTypeMaterialSpend> selected)
    {
        foreach (var spend in selected) InventoryChanges.Consume(account, spend.Item, spend.Consumed);
    }
}
