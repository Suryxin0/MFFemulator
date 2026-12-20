using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Timeline;

public sealed record TimelineRoster(int DeckNumber, int StartIndex, IReadOnlyList<AccountCharacter?> Heroes)
{
    private const int HeroesPerTeam = 3;

    public AccountCharacter Leader => Heroes[StartIndex]!;

    public static TimelineRoster? Read(Account account)
    {
        if (AccountProgressFragments.Read(account, "accountInfo") is not JsonObject profile ||
            profile["heroID"] is not JsonArray deck) return null;
        var saved = TimelineState.Saved(account);
        var number = (int?)saved?["defenseDeckNo"] ?? (int?)profile["curDeckNo"] ?? 1;
        if (number <= 0 || number > (deck.Count + HeroesPerTeam - 1) / HeroesPerTeam) return null;
        var heroes = new AccountCharacter?[HeroesPerTeam];
        var team = deck.Skip((number - 1) * HeroesPerTeam).Take(HeroesPerTeam).ToArray();
        for (var slot = 0; slot < team.Length; slot++)
            if ((long?)team[slot] is > 0 and var id)
                heroes[slot] = account.Characters.FirstOrDefault(character => character.CharacterId == id);
        var first = Array.FindIndex(heroes, hero => hero is not null);
        if (first < 0) return null;
        var start = (int?)saved?["defenseStartIdx"] ??
            (profile["startIdx"] is JsonArray positions ? (int?)positions.ElementAtOrDefault(number - 1) : null);
        var leader = start is >= 0 and < HeroesPerTeam && heroes[start.Value] is not null ? start.Value : first;
        return new(number, leader, heroes);
    }
}
