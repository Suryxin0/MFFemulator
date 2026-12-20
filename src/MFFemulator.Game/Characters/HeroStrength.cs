using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Characters;

public sealed class HeroStrength(HigherGrowthContent heroes)
{
    public long? Score(Account account, int group)
    {
        var roster = account.Characters.Select(character => (Character: character, Form: heroes.Heroes.GetValueOrDefault(character.CharacterId)))
            .Where(row => row.Form is not null && (group == 0 || row.Form.Group == group))
            .GroupBy(row => row.Form!.Group)
            .Select(team => team.Max(row => ScoreHero(row.Character, row.Form!))).ToArray();
        return roster.Length == 0 ? null : roster.Sum();
    }

    public (Account Account, long Score)[] Rankings(IEnumerable<Account> accounts, int group) => accounts
        .Select(account => (Account: account, Score: Score(account, group))).Where(row => row.Score is not null)
        .Select(row => (row.Account, Score: row.Score!.Value)).OrderByDescending(row => row.Score)
        .ThenBy(row => row.Account.Id).ToArray();

    private static long ScoreHero(AccountCharacter character, HigherHero form)
    {
        var details = JsonNode.Parse(character.DetailsJson);
        var paidSkillLevels = details?["skill"] is JsonArray skills ? skills.OfType<JsonValue>()
            .Where(value => value.TryGetValue<int>(out var id) && id > 0)
            .Sum(value => Math.Max(0, value.GetValue<int>() % 100 - 1)) : 0;
        return DispatchService.EstimateScore(form.Tier, form.Grade) + paidSkillLevels * 300L;
    }
}
