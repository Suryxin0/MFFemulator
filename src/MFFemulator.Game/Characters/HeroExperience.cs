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
        hero.Experience = checked(hero.Experience + experience);
        while (hero.Level < rule.MaximumLevel && hero.Experience >= content.Thresholds[hero.Level])
        {
            hero.Experience -= content.Thresholds[hero.Level];
            hero.Level++;
        }
        if (hero.Level == rule.MaximumLevel) hero.Experience = 0;
        if (hero.Level == oldLevel) return;
        var draw = random ?? RandomNumberGenerator.GetInt32;
        var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
        foreach (var node in details["equipments"]!.AsArray())
        {
            var equipment = node!.AsObject();
            if (!content.AutomaticEquipment.TryGetValue((int)equipment["id"]!, out var current)) continue;
            while (content.AutomaticEquipment.TryGetValue(current.Id + 1, out var next)
                   && next.HeroGroupId == current.HeroGroupId && next.Slot == current.Slot
                   && next.Rank == current.Rank + 1 && next.RequiredLevel <= hero.Level)
            {
                if (next.OptionGroup != 0)
                {
                    var options = content.Options[next.OptionGroup];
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
