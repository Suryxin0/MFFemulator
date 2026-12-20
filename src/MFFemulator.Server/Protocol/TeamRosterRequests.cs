using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Teams;

namespace MFFemulator.Server.Protocol;

internal static class TeamRosterRequests
{
    public static TeamRosterAction? Parse(string operation, IReadOnlyDictionary<string, string> fields) => operation switch
    {
        "UnlockDeck" => new UnlockTeamDeck(),
        "EquipStrikerSlot" when Number(fields, "targetHeroGroupID", out var target) &&
            Number(fields, "strikerHeroGroupID", out var striker) && Number(fields, "equipType", out var type) &&
            type is 1 or 2 => new SetTeamStriker(target, striker, type == 1),
        "SetRepHero" when Number(fields, "hi", out var hero) => new SetRepresentative(hero),
        _ => null,
    };

    public static JsonObject Project(TeamRosterChange result, long now)
    {
        var desc = new JsonObject();
        if (result.PurchasedDecks is { } count)
        {
            desc["numDecksPurchased"] = count;
            desc["ugi"] = result.Currency;
        }
        if (result.Hero is { } hero) desc["hero"] = new JsonArray(hero);
        if (result.Representative is { } representative) desc["repHeroId"] = representative;
        if (result.RepresentativeIcon is { } icon) desc["repIconId"] = icon;
        return new() { ["now"] = now, ["err"] = 0, ["desc"] = desc };
    }

    private static bool Number(IReadOnlyDictionary<string, string> fields, string name, out int number) =>
        int.TryParse(fields.GetValueOrDefault(name), NumberStyles.None, CultureInfo.InvariantCulture, out number);
}
