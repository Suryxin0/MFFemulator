using System.Text.Json;

namespace MFFemulator.Server.Protocol;

internal static class MutationFingerprint
{
    // The active account and generation scope are enforced by the receipt
    // store. Canonical parameter ordering does not erase the client cKey.
    public static string For(IReadOnlyDictionary<string, string> p) =>
        JsonSerializer.Serialize(p.Where(x => x.Key != "uID").OrderBy(x => x.Key, StringComparer.Ordinal));
}
