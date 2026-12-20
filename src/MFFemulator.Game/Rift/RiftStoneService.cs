using System.IO.Compression;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Rift;

public sealed record RiftStoneRecipe(int Group, int Item, int Grade, int Material, int Required, int Price,
    int DisassemblyItem, int DisassemblyQuantity, int DisassemblyPrice);

public sealed record RiftStoneContent(IReadOnlyDictionary<int, RiftStoneRecipe> Recipes,
    IReadOnlyDictionary<int, int> MaterialTypes)
{
    public static RiftStoneContent Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var content = new GZipStream(file, CompressionMode.Decompress);
        var data = JsonNode.Parse(content)!.AsObject();
        if ((int?)data["schemaVersion"] != 1 || (string?)data["sourceVersion"] != items.ClientVersion ||
            !string.Equals((string?)data["bundleSha256"], items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{path}: challenge content source or schema differs from the active item index.");

        var definitions = items.Items.ToDictionary(item => item.ItemId);
        var recipes = data["riftStoneRecipes"]!.AsArray().Select(entry =>
        {
            var row = entry!.AsObject();
            return new RiftStoneRecipe((int)row["groupid"]!, (int)row["id"]!, (int)row["grade"]!, (int)row["requireItemId"]!,
                (int)row["requireQty"]!, (int)row["requirePrice"]!, (int)row["disassembleItemId"]!,
                (int)row["disassembleQty"]!, (int)row["disassemblePrice"]!);
        }).ToDictionary(row => row.Item);
        if (recipes.Count == 0 || recipes.Values.Any(row =>
            row.Grade < 2 || row.Required <= 0 || row.Price < 0 || row.DisassemblyQuantity <= 0 || row.DisassemblyPrice < 0 ||
            !IsMaterial(row.Item) || !IsMaterial(row.Material) || !IsMaterial(row.DisassemblyItem) ||
            !FollowsChain(row)))
            throw new InvalidDataException($"{path}: invalid rank material recipe chain.");

        var materialTypes = recipes.Values.SelectMany(row => new[] { row.Item, row.Material, row.DisassemblyItem })
            .Distinct().ToDictionary(id => id, id => definitions[id].ItemType);
        return new(recipes, materialTypes);

        bool IsMaterial(int id) => definitions.TryGetValue(id, out var item) && RewardInventory.IsPlainReward(item);
        bool FollowsChain(RiftStoneRecipe row) => row.Grade == 2
            ? row.Material == row.DisassemblyItem && !recipes.ContainsKey(row.Material)
            : recipes.TryGetValue(row.Material, out var previous) && previous.Group == row.Group
                && previous.Grade == row.Grade - 1 && previous.DisassemblyItem == row.DisassemblyItem;
    }
}

public sealed record RiftStoneResult(int Item, int Quantity, long Gold, IReadOnlyList<AccountItem> Granted,
    IReadOnlyList<AccountItem> Spent);

public sealed class RiftStoneService(IAccountReceiptStore accounts, RiftStoneContent content, RewardInventory inventory)
{
    public const int ItemType = 131;

    public Task<JsonObject?> ChangeAsync(AccountSession session, int item, long serial, int count, bool disassemble,
        string? fingerprint, Func<Account, RiftStoneResult, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, disassemble ? "disassemble" : "compose", fingerprint, (account, now) =>
        {
            if (count <= 0 || !content.Recipes.TryGetValue(item, out var recipe)) return null;
            var source = account.Items.SingleOrDefault(row => row.InstanceId == serial);
            var required = disassemble ? 1 : (long)recipe.Required * count;
            var material = disassemble ? item : recipe.Material;
            if (source is null || source.ItemId != material || source.ItemType != content.MaterialTypes[material] ||
                source.Quantity < required)
                return null;

            var result = disassemble ? recipe.DisassemblyItem : item;
            var quantity = disassemble ? recipe.DisassemblyQuantity : count;
            var price = disassemble ? recipe.DisassemblyPrice : (long)recipe.Price * count;
            InventoryChanges.Consume(account, source, required);
            var gold = CurrencyChanges.Spend(account, "gcoin", price);
            return respond(account, new(result, quantity, gold, inventory.Add(account, result, quantity), [source]), now);
        }, token);

    public Task<JsonObject?> AutoComposeAsync(AccountSession session, int item, int count,
        IReadOnlyDictionary<long, long> materials, string? fingerprint,
        Func<Account, RiftStoneResult, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, "auto", fingerprint, (account, now) =>
        {
            if (count <= 0 || !content.Recipes.ContainsKey(item) || materials.Count == 0) return null;
            var selected = account.Items.Where(row => materials.ContainsKey(row.InstanceId)).ToArray();
            if (selected.Length != materials.Count || selected.Any(row => !content.MaterialTypes.TryGetValue(row.ItemId, out var type) ||
                row.ItemType != type ||
                materials[row.InstanceId] <= 0 || row.Quantity < materials[row.InstanceId])) return null;

            var supplied = selected.GroupBy(row => row.ItemId)
                .ToDictionary(group => group.Key, group => group.Sum(row => materials[row.InstanceId]));
            long price = 0;
            long production = count;
            for (var target = item; content.Recipes.TryGetValue(target, out var recipe); target = recipe.Material)
            {
                price = checked(price + production * recipe.Price);
                var required = checked(production * recipe.Required);
                supplied.Remove(recipe.Material, out var provided);
                if (provided > required) return null;
                production = required - provided;
            }
            if (production != 0 || supplied.Count != 0) return null;

            foreach (var source in selected) InventoryChanges.Consume(account, source, materials[source.InstanceId]);
            var gold = CurrencyChanges.Spend(account, "gcoin", price);
            return respond(account, new(item, count, gold, inventory.Add(account, item, count), selected), now);
        }, token);

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string? fingerprint,
        Func<Account, long, JsonObject?> run, CancellationToken token) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancellation) =>
        {
            // The stored prefix also covers the earlier rift-stone-only content.
            var key = fingerprint is null ? null : $"rift-stones:{operation}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancellation) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            if (run(account, now) is not { } result) return null;
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, token);
}
