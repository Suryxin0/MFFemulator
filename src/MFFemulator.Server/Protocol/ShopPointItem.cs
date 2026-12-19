using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Server.Protocol;

internal static class ShopPointItem
{
    // This stock token has no source, purchase, or spend in the supported catalog.
    // Only its presentation is reused. The account balance is the source of funds.
    internal const int Id = 365;
    internal const int Type = 601;

    public static JsonObject Project(Account account) => new()
    {
        ["isn"] = 6_000_000_000_000_000_365L,
        ["id"] = Id,
        ["type"] = Type,
        ["qty"] = Math.Min(ShopPoints.Balance(account), int.MaxValue),
        ["lockYN"] = 0,
        ["wear"] = 0,
        ["opt"] = "",
        ["enPt"] = 0,
        ["enLv"] = 0,
    };
}
