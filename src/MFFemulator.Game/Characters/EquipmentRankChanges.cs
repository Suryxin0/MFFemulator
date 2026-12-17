using System.Text.Json.Nodes;

namespace MFFemulator.Game.Characters;

internal static class EquipmentRankChanges
{
    internal static void Advance(JsonObject state, EquipmentDefinition target, EquipmentContent content, Func<int, int, int> draw)
    {
        state["id"] = target.Id;
        state["ep"] = 0;
        if (target.OptionGroup == 0) return;
        var text = (string?)state["opt"] ?? "";
        var rows = content.Options[target.OptionGroup];
        EquipmentOption option;
        if (text.Length != 0)
            option = rows.Single(x => x.Type == int.Parse(text.Split(',')[0].Split('-')[1]));
        else
        {
            var roll = draw(0, rows.Sum(x => x.Weight));
            option = rows.First(x => (roll -= x.Weight) < 0);
        }
        var encoded = $"{target.OptionGroup}-{option.Type}-{draw(option.Minimum, option.Maximum + 1)}";
        state["opt"] = text.Length == 0 ? encoded : text + "," + encoded;
    }
}
