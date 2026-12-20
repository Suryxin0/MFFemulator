using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

public sealed class PlayerProfileRequests(PlayerProfileService profiles)
{
    public Task<JsonObject?> RenameAsync(AccountSession session, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        if (!long.TryParse(fields.GetValueOrDefault("isn"), NumberStyles.None, CultureInfo.InvariantCulture, out var serial)
            || ReadNickname(fields.GetValueOrDefault("nick")) is not { } name)
            return Task.FromResult<JsonObject?>(null);
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        return profiles.RenameAsync(session, serial, name, fingerprint, (item, now) => Reply(now, new()
        {
            ["itemtype"] = PlayerProfileService.NicknameTicketType,
            ["isn"] = item.InstanceId,
            ["itemQty"] = item.Quantity,
        }), token);
    }

    public Task<JsonObject?> SaveOptionsAsync(AccountSession session, IReadOnlyDictionary<string, string> fields,
        CancellationToken token) => fields.GetValueOrDefault("srvPush") is ("0" or "1") and var enabled
        ? profiles.SaveOptionsAsync(session, enabled == "1", now => Reply(now, new JsonObject()), token)
        : Task.FromResult<JsonObject?>(null);

    private static string? ReadNickname(string? encoded)
    {
        if (string.IsNullOrEmpty(encoded)) return null;
        try { return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return null; }
        catch (DecoderFallbackException) { return null; }
    }
}
