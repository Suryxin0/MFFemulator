using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Characters;

// Uses the same per-level subtraction and free equipment ladder as the old
// ordinary EXP-chip planner, with thresholds/options rebuilt from 12.4.1.
public static class HeroExperience
{
    public static void Add(AccountCharacter hero, long experience, HeroGrowthContent content,
        Func<int, int, int>? random = null)
    {
        if (!content.Ranks.TryGetValue(hero.CharacterId, out var rule)) return;
        if (hero.Level >= rule.MaximumLevel) return;
        var oldLevel = hero.Level;
        if (AddToCap(hero, experience, rule.MaximumLevel, level => content.Thresholds[level]) && hero.Level > oldLevel)
            UpgradeEquipment(hero, content.AutomaticEquipment, content.Options, random);
    }

    internal static bool AddToCap(AccountCharacter hero, long added, int cap, Func<int, long> thresholdFor)
    {
        var level = hero.Level;
        var exp = checked(hero.Experience + added);
        while (level < cap)
        {
            var threshold = thresholdFor(level);
            if (threshold <= 0) return false;
            if (exp < threshold) break;
            exp -= threshold;
            level++;
        }
        hero.Level = level;
        hero.Experience = level == cap ? 0 : exp;
        return true;
    }

    internal static void UpgradeEquipment(AccountCharacter hero, IReadOnlyDictionary<int, HeroEquipmentRule> automatic,
        IReadOnlyDictionary<int, IReadOnlyList<HeroOptionRule>> optionGroups, Func<int, int, int>? random = null)
    {
        var draw = random ?? RandomNumberGenerator.GetInt32;
        var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
        foreach (var node in details["equipments"]!.AsArray())
        {
            var equipment = node!.AsObject();
            if (!automatic.TryGetValue((int)equipment["id"]!, out var current)) continue;
            while (automatic.TryGetValue(current.Id + 1, out var next)
                   && next.HeroGroupId == current.HeroGroupId && next.Slot == current.Slot
                   && next.Rank == current.Rank + 1 && next.RequiredLevel <= hero.Level)
            {
                if (next.OptionGroup != 0)
                {
                    var options = optionGroups[next.OptionGroup];
                    var text = (string)equipment["opt"]!;
                    var inherited = text.Length == 0 ? (int?)null : int.Parse(text.Split(',')[0].Split('-')[1]);
                    HeroOptionRule selected;
                    if (inherited is { } type) selected = options.Single(x => x.Type == type);
                    else
                    {
                        var roll = draw(0, options.Sum(x => x.Probability));
                        selected = options.First(x => (roll -= x.Probability) < 0);
                    }
                    var added = $"{next.OptionGroup}-{selected.Type}-{draw(selected.Minimum, selected.Maximum + 1)}";
                    equipment["opt"] = text.Length == 0 ? added : text + "," + added;
                }
                equipment["id"] = next.Id;
                equipment["ep"] = 0;
                current = next;
            }
        }
        hero.DetailsJson = details.ToJsonString();
    }
}
