using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.WorldBoss;

public sealed record RaidPotentialProgress(int Group, int Points);

public sealed class WorldBossPotentialService(WorldBossContent bosses, HigherGrowthContent growth, EquipmentContent equipment)
{
    private const int ProbabilityUnit = 1_000_000;

    internal IReadOnlyList<RaidPotentialProgress> Award(Account account, WorldBossStage stage,
        IReadOnlyList<int> team, IReadOnlyList<int> helpers)
    {
        var active = team.ToHashSet();
        var supports = helpers.ToHashSet();
        var results = new List<RaidPotentialProgress>();
        foreach (var hero in account.Characters)
        {
            if (!growth.Heroes.TryGetValue(hero.CharacterId, out var form) ||
                !active.Contains(form.Group) && !supports.Contains(form.Group)) continue;
            var state = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            var potential = (int?)state["pg"] ?? 0;
            var grade = potential + 1;
            if (!bosses.PotentialSearch.TryGetValue((form.Group, grade), out var search) ||
                !growth.Potentials.TryGetValue($"{form.Group}:{grade}", out var definition) ||
                !CanSearch(stage, hero, form, state, definition)) continue;

            var rate = ProbabilityUnit;
            if (!active.Contains(form.Group))
            {
                var assist = stage.Type == bosses.MythicType ? bosses.MythicAssist :
                    bosses.IsLegendOrMythic(stage) ? bosses.LegendAssist : null;
                if (assist is null || form.Tier < assist.Tier || (int?)state["grade"] < assist.Grade ||
                    (int?)state["aLv"] < assist.Mastery || hero.Level < assist.Level) continue;
                rate = assist.PotentialRate;
            }
            var points = (int?)state["psp"] ?? 0;
            if (points >= definition.SearchPoints) continue;
            var roll = search.Outcomes.Length == 1 ? 0 : RandomNumberGenerator.GetInt32(ProbabilityUnit);
            var outcome = search.Outcomes.First(row => (roll -= row.Weight) < 0);
            var next = (int)Math.Min(definition.SearchPoints, points + (long)outcome.Points * rate / ProbabilityUnit);
            if (next <= points) continue;
            state["psp"] = next;
            hero.DetailsJson = state.ToJsonString();
            results.Add(new(form.Group, next));
        }
        return results;
    }

    private bool CanSearch(WorldBossStage stage, AccountCharacter hero, HigherHero form, JsonObject state,
        PotentialRule rule)
    {
        int Config(string name) => growth.Constants[name];
        var minGrade = Config("REQ_POTENTIAL_SEARCH_GRADE");
        if ((int?)state["grade"] < minGrade) return false;
        return rule.Band switch
        {
            1 when stage.Type is 1 or 2 or 4 or 5 => form.Tier >= Config("REQ_POTENTIAL_SEARCH_TIER") &&
                hero.Level >= Config("REQ_POTENTIAL_SEARCH_LEVEL") &&
                (int?)state["aLv"] >= Config("REQ_POTENTIAL_SEARCH_MASTERY") &&
                GearReady(state, form.Group, Config("REQ_POTENTIAL_SEARCH_GEAR")),
            2 when bosses.IsLegendOrMythic(stage) => form.Tier >= 3 && hero.Level >= Config("REQ_INFINITY_UPGRADE_LEVEL") &&
                GearReady(state, form.Group, Config("REQ_INFINITY_UPGRADE_GEAR")),
            3 when stage.Type >= bosses.LastLegendType => form.Tier == 4 &&
                hero.Level >= Config("REQ_INFINITY_UPGRADE_LEVEL_TIER4"),
            _ => false,
        };
    }

    private bool GearReady(JsonObject state, int group, int rank) => state["equipments"] is JsonArray gear &&
        Enumerable.Range(1, 4).All(slot => gear.OfType<JsonObject>().Any(item => (int?)item["type"] == slot &&
            (int?)item["id"] is { } id && equipment.Equipment.TryGetValue(id, out var row) &&
            row.Group == group && row.Slot == slot && row.Rank >= rank));
}
