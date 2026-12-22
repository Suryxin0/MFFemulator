using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Rift;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class RiftStoneRequests(RiftStoneService stones)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        if (operation == "AutoComposeRankupItem")
        {
            if (!Number(fields, "targetItemID", out var target) || !Number(fields, "targetCount", out var count) ||
                ParseMaterials(fields.GetValueOrDefault("materials")) is not { } materials)
                return Task.FromResult<JsonObject?>(null);
            return stones.AutoComposeAsync(session, target, count, materials, fingerprint, AutoResponse, token);
        }

        if (!Number(fields, "targetItemId", out var item) ||
            !long.TryParse(fields.GetValueOrDefault("isn"), NumberStyles.None, CultureInfo.InvariantCulture, out var serial))
            return Task.FromResult<JsonObject?>(null);
        var disassemble = operation == "T2DisassembleHeroMap";
        var quantity = 1;
        if (!disassemble && !Number(fields, "qty", out quantity)) return Task.FromResult<JsonObject?>(null);
        return stones.ChangeAsync(session, item, serial, quantity, disassemble, fingerprint, DirectResponse, token);
    }

    internal static Dictionary<long, long>? ParseMaterials(string? encoded)
    {
        if (string.IsNullOrEmpty(encoded)) return null;
        string text;
        try { text = Encoding.ASCII.GetString(Convert.FromBase64String(encoded.Replace(' ', '+'))); }
        catch (FormatException) { return null; }
        var materials = new Dictionary<long, long>();
        foreach (var material in text.Split(','))
        {
            var pair = material.Split(':');
            if (pair.Length != 2 || !long.TryParse(pair[0], NumberStyles.None, CultureInfo.InvariantCulture, out var serial) ||
                !int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out var quantity) || quantity <= 0)
                return null;
            materials[serial] = materials.GetValueOrDefault(serial) + quantity;
        }
        return materials;
    }

    private static JsonObject DirectResponse(Account account, RiftStoneResult outcome, long now) => Reply(now, new()
    {
        ["isn"] = outcome.Spent[0].InstanceId, ["qty"] = outcome.Spent[0].Quantity, ["coin"] = outcome.Gold,
        ["ugi"] = CurrencyChanges.Project(account),
        ["updateItemList"] = new JsonArray(outcome.Granted.Select(InventoryChanges.ProjectItem).ToArray()),
    });

    private static JsonObject AutoResponse(Account account, RiftStoneResult outcome, long now) => Reply(now, new()
    {
        ["ugi"] = CurrencyChanges.Project(account),
        ["updateItemList"] = new JsonArray(outcome.Granted.Concat(outcome.Spent.OrderByDescending(row => row.ItemId))
            .Select(InventoryChanges.ProjectItem).ToArray()),
        ["attachedItemList"] = new JsonArray(new JsonObject
        {
            ["hl"] = 0, ["ahgi"] = 0, ["cx"] = 0, ["jp"] = 0,
            ["type"] = 100, ["value"] = outcome.Item, ["qty"] = outcome.Quantity,
        }),
    });
}
