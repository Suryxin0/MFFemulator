using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal static class HeroTypeMaterialRequests
{
    internal static Task<JsonObject?> HandleAsync(HeroTypeService service, AccountSession session, string operation,
        IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken)
    {
        HeroTypeMaterialAction? action = operation switch
        {
            "ConvertHeroAttributeEnchantKit" when Number(fields, "count", out var count) &&
                long.TryParse(fields.GetValueOrDefault("isn"), NumberStyles.None, CultureInfo.InvariantCulture,
                    out var serial) => new ConvertHeroTypeMaterial(serial, count),
            "AutoConvertHeroAttributeEnchantKit" when Number(fields, "targetItemID", out var target) &&
                Number(fields, "targetCount", out var count) &&
                RiftStoneRequests.ParseMaterials(fields.GetValueOrDefault("materials")) is { } materials =>
                new AutoConvertHeroTypeMaterial(target, count, materials),
            "DisassembleHeroAttributeEnchantMaterial" when
                RiftStoneRequests.ParseMaterials(fields.GetValueOrDefault("isnList")) is { } materials =>
                new DisassembleHeroTypeMaterial(materials),
            _ => null,
        };
        if (action is null) return Task.FromResult<JsonObject?>(null);
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        return service.ProcessMaterialsAsync(session, action, operation, fingerprint,
            (account, outcome, now) => Project(account, action, outcome, now), cancellationToken);
    }

    private static JsonObject Project(Account account, HeroTypeMaterialAction action, HeroTypeMaterialResult outcome, long now)
    {
        var desc = new JsonObject { ["ugi"] = CurrencyChanges.Project(account) };
        if (action is AutoConvertHeroTypeMaterial auto)
        {
            desc["updateItemList"] = new JsonArray(outcome.Granted.Concat(outcome.Spent.Select(x => x.Item))
                .Select(InventoryChanges.ProjectItem).ToArray());
            desc["attachedItemList"] = new JsonArray(new JsonObject
            {
                ["hl"] = 0, ["ahgi"] = 0, ["cx"] = 0, ["jp"] = 0,
                ["type"] = 100, ["value"] = auto.Target, ["qty"] = outcome.Produced,
            });
        }
        else
        {
            desc["updateItem"] = new JsonArray(outcome.Granted.Select(InventoryChanges.ProjectItem).ToArray());
            desc["success"] = new JsonArray(outcome.Spent.Select(x => new JsonObject
                { ["isn"] = x.Item.InstanceId, ["qty"] = x.Item.Quantity }).ToArray());
            if (action is ConvertHeroTypeMaterial)
            {
                var spent = outcome.Spent[0];
                desc["useConvertItemList"] = new JsonArray(new JsonObject
                    { ["isn"] = spent.Item.InstanceId, ["count"] = spent.Consumed });
            }
            else desc["fail"] = new JsonArray();
        }
        return Reply(now, desc);
    }
}
