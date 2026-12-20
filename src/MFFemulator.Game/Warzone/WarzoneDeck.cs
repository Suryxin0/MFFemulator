using System.Globalization;

namespace MFFemulator.Game.Warzone;

public sealed record WarzoneDeckSlot(int HeroGroup, int DeckSlot, int StartSlot, int Buff)
{
    public string Save() => FormattableString.Invariant($"{HeroGroup}-{DeckSlot}-{StartSlot}-{Buff}");

    public static WarzoneDeckSlot? Parse(string value)
    {
        var columns = value.Split('-');
        if (columns.Length != 4 || !Number(columns[0], out var hero) || !Number(columns[1], out var deckSlot) ||
            !Number(columns[2], out var startSlot) || !Number(columns[3], out var buff)) return null;
        return new(hero, deckSlot, startSlot, buff);
    }

    private static bool Number(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}

public sealed record WarzoneDeck(WarzoneDeckSlot[] Slots, int TeamBuffPreset);
