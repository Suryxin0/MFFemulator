using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Infrastructure.Content;

public static class StarterProgress
{
    public static List<AccountProgress> Create(AccountTemplate template, long initializedAt)
    {
        return template.Progress.Select(fragment => new AccountProgress
        {
            Name = fragment.Name,
            ValueJson = Initialize(fragment, initializedAt)
        }).ToList();
    }

    private static string Initialize(TemplateProgress fragment, long initializedAt)
    {
        // These anchors are established by the legacy account ownership audit.
        // Opaque calendar fields retain their captured values until verified.
        if (fragment.Name is not ("accountInfo" or "ugi")) return fragment.ValueJson;
        var value = JsonNode.Parse(fragment.ValueJson)!.AsObject();
        string[] anchors = fragment.Name == "ugi"
            ? ["geCTime", "gbplrt"]
            : ["regTime", "llTime", "eCTime", "lastDeleteBuddyTime", "lastEarningTimeOfBuddyPoint"];
        foreach (var field in anchors) value[field] = initializedAt;
        return value.ToJsonString();
    }
}
