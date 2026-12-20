using System.Text.Json.Nodes;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Server.Protocol;

internal static class LobbyThemeResponses
{
    internal static void WriteList(JsonObject desc, LobbyThemes themes)
    {
        desc[LobbyThemeService.OwnedField] = LobbyThemeService.OwnedThemes(themes);
        desc[LobbyThemeService.SelectedField] = themes.Selected;
    }

    internal static JsonObject Change(LobbyThemeChange result, long now)
    {
        var desc = new JsonObject();
        WriteList(desc, result.Themes);
        if (result.Item is { } item)
        {
            desc["lobbyThemeID"] = result.Theme;
            desc["itemtype"] = LobbyThemeService.ItemType;
            desc["isn"] = item.InstanceId;
            desc["qty"] = item.Quantity;
        }
        return WarFields.Reply(now, desc);
    }
}
