using System.Text.Json.Nodes;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Server.Protocol;

internal static class PowerSavingThemeResponses
{
    internal static JsonObject List(PowerSavingThemes themes, long now)
    {
        var desc = new JsonObject();
        WriteList(desc, themes);
        return Reply(desc, now);
    }

    internal static void WriteList(JsonObject desc, PowerSavingThemes themes)
    {
        desc["themeList"] = string.Join(",", themes.Owned);
        desc["currThemeID"] = themes.Selected;
    }

    internal static JsonObject Change(PowerSavingThemeChange result, long now)
    {
        var desc = new JsonObject { ["themeID"] = result.Theme };
        if (result.Item is { } item)
        {
            desc["isn"] = item.InstanceId;
            desc["qty"] = item.Quantity;
        }
        return Reply(desc, now);
    }

    private static JsonObject Reply(JsonObject desc, long now) =>
        new() { ["err"] = 0, ["now"] = now, ["desc"] = desc };
}
