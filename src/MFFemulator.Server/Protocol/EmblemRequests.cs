using System.Globalization;
using System.Text;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Server.Protocol;

internal static class EmblemRequests
{
    public static EmblemAction? Parse(string operation, IReadOnlyDictionary<string, string> p) => operation switch
    {
        "LevelUpEmblem" when Int(p.GetValueOrDefault("emblemID"), out var id) &&
            Int(p.GetValueOrDefault("targetLevel"), out var level) &&
            Serial(p.GetValueOrDefault("material1ISN"), out var map) &&
            Serial(p.GetValueOrDefault("material2ISN"), out var common) => new GrowEmblem(id, level, map, common),
        "GetEmblemCollectionReward" when Int(p.GetValueOrDefault("collectionID"), out var collection) &&
            Int(Decode(p.GetValueOrDefault("reward")), out var total) => new ClaimEmblemCollection(collection, total),
        "GetEmblemSupportSlotReward" => new ClaimEmblemSupport(),
        "AcquireMailItem" when p.GetValueOrDefault("chosenType") == "2" &&
            Serial(p.GetValueOrDefault("mailNo"), out var number) && number > 0 &&
            Int(p.GetValueOrDefault("pickItemID"), out var item) => new ChooseEmblemReward(number, item),
        _ => null,
    };

    private static string? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try { return Encoding.ASCII.GetString(Convert.FromBase64String(text)); }
        catch (FormatException) { return null; }
    }

    private static bool Int(string? value, out int result) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result > 0;

    private static bool Serial(string? value, out long result) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result);
}
