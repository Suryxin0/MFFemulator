using System.Text.Json.Nodes;

namespace MFFemulator.Game.Characters;

internal static class EquipmentRankChanges
{
    internal static bool AdvanceTo(JsonObject hero, int group, int rank, EquipmentContent content, Func<int, int, int> draw)
    {
        if (hero["equipments"] is not JsonArray rows) return false;
        foreach (var slot in Enumerable.Range(1, 4))
        {
            var gear = rows.SingleOrDefault(x => (int?)x?["type"] == slot)?.AsObject();
            if (gear is null || (int?)gear["id"] is not { } id || !content.Equipment.TryGetValue(id, out var current)
                || current.Group != group || current.Slot != slot) return false;
            while (current.Rank < rank)
            {
                if (NextRank(current, content) is not { } next) return false;
                Advance(gear, next, content, draw);
                current = next;
            }
        }
        return true;
    }

    internal static bool CompleteBaseline(JsonObject hero, JsonArray initialEquipment, int group, int rank,
        EquipmentContent content, Func<int, int, int> draw)
    {
        if (hero["equipments"] is not JsonArray rows) return false;
        foreach (var initial in initialEquipment)
        {
            var step = content.Equipment[(int)initial!["id"]!];
            var gear = rows.SingleOrDefault(x => (int?)x?["type"] == step.Slot)?.AsObject();
            if (gear is null || (int?)gear["id"] is not { } id || !content.Equipment.TryGetValue(id, out var current)
                || current.Group != group || current.Slot != step.Slot) return false;

            var remaining = ((string?)gear["opt"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            int? type = remaining.Count == 0 ? null : ReadOptionType(remaining[0]);
            var completed = new List<string>();
            var added = false;
            while (step.Rank < rank)
            {
                if (NextRank(step, content) is not { } next) return false;
                step = next;
                var optionGroup = step.OptionGroup;
                if (optionGroup == 0) continue;

                var prefix = $"{optionGroup}-";
                var existing = remaining.FindIndex(x => x.StartsWith(prefix, StringComparison.Ordinal));
                if (existing >= 0)
                {
                    completed.Add(remaining[existing]);
                    remaining.RemoveAt(existing);
                    continue;
                }

                var rules = content.Options[optionGroup];
                var inherited = rules.SingleOrDefault(x => x.Type == type);
                var option = inherited ?? DrawType(rules, draw);
                type ??= option.Type;
                completed.Add(Encode(optionGroup, option, draw));
                added = true;
            }

            if (current.Rank < rank)
            {
                gear["id"] = step.Id;
                gear["ep"] = 0;
            }
            if (added) gear["opt"] = string.Join(',', completed.Concat(remaining));
        }
        return true;
    }

    internal static void Advance(JsonObject state, EquipmentDefinition target, EquipmentContent content, Func<int, int, int> draw)
    {
        state["id"] = target.Id;
        state["ep"] = 0;
        if (target.OptionGroup == 0) return;
        var text = (string?)state["opt"] ?? "";
        var rows = content.Options[target.OptionGroup];
        var option = text.Length == 0 ? DrawType(rows, draw) : rows.Single(x => x.Type == ReadOptionType(text.Split(',')[0]));
        var encoded = Encode(target.OptionGroup, option, draw);
        state["opt"] = text.Length == 0 ? encoded : text + "," + encoded;
    }

    private static EquipmentDefinition? NextRank(EquipmentDefinition current, EquipmentContent content) =>
        content.Transitions.TryGetValue(current.Id, out var step)
        && content.Equipment.TryGetValue(step.Target, out var next)
        && next.Group == current.Group && next.Slot == current.Slot && next.Rank == current.Rank + 1
            ? next : null;

    private static int ReadOptionType(string option) => int.Parse(option.Split('-')[1]);

    private static EquipmentOption DrawType(IReadOnlyList<EquipmentOption> rows, Func<int, int, int> draw)
    {
        var roll = draw(0, rows.Sum(x => x.Weight));
        return rows.First(x => (roll -= x.Weight) < 0);
    }

    private static string Encode(int group, EquipmentOption option, Func<int, int, int> draw) =>
        $"{group}-{option.Type}-{draw(option.Minimum, option.Maximum + 1)}";
}
