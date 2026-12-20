using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Inventory;

public sealed record InventoryCapacityContent(string SourceVersion, string BundleSha256, int Slots, int CrystalCost)
{
    public static InventoryCapacityContent Load(string path, ItemIndexContent index)
    {
        var content = JsonSerializer.Deserialize<InventoryCapacityContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (content is null || content.SourceVersion != index.ClientVersion ||
            content.BundleSha256 != index.Source.BundleSha256 || content.Slots <= 0 || content.CrystalCost <= 0)
            throw new InvalidDataException("Inventory capacity rules do not match the content index.");
        return content;
    }
}

public sealed class InventoryCapacityService(IAccountReceiptStore accounts, InventoryCapacityContent content)
{
    public Task<JsonObject?> ExpandAsync(AccountSession session, string? fingerprint, CancellationToken token) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancellationToken) =>
        {
            var key = fingerprint is null ? null : $"inventory:expand:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancellationToken) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();

            if (AccountProgressFragments.Read(account, "maxis")?.GetValue<int>() is not int previousSlots)
                return null;
            var slots = checked(previousSlots + content.Slots);
            if (!CurrencyChanges.TrySpendCrystals(account, content.CrystalCost)) return null;

            AccountProgressFragments.Save(account, "maxis", JsonValue.Create(slots));
            var response = new JsonObject
            {
                ["err"] = 0,
                ["now"] = now,
                ["desc"] = new JsonObject { ["maxis"] = slots, ["ugi"] = CurrencyChanges.Project(account) },
            };
            if (key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, token);
}
