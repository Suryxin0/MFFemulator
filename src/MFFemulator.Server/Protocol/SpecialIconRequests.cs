using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class SpecialIconRequests(SpecialIconService icons)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        if (operation == "UseItem" && long.TryParse(fields.GetValueOrDefault("isn"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var serial))
            return icons.UseAsync(session, serial, fingerprint, (stack, icon, now) => Reply(now, new()
            {
                ["itemtype"] = SpecialIconService.ItemType, ["isn"] = stack.InstanceId,
                ["qty"] = stack.Quantity, ["repIcon"] = icon,
            }), token);
        if (operation == "SetRepIcon" && Number(fields, "itemId", out var iconId))
            return icons.SelectAsync(session, iconId, fingerprint,
                (icon, now) => Reply(now, new() { ["repIconId"] = icon }), token);
        return Task.FromResult<JsonObject?>(null);
    }
}
