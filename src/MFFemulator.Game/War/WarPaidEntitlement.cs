using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Story;

public enum WarPaidKind { EpicDeluxe = 1, LegendChest = 2, LegendExtra = 3 }

public sealed record WarPaidEntitlement(WarPaidKind Kind, int Ability, int Group, int StandardGoods = 0,
    bool ChestReserved = false)
{
    public static JsonArray TermServices(Account account) =>
        AccountProgressFragments.Read(account, "termServiceList")?.AsArray() ?? new JsonArray();

    public static JsonObject? CashBox(Account account) =>
        AccountProgressFragments.Read(account, "dynamicStoryInfo")?.AsObject();

    internal static bool OwnsAbility(Account account, int ability, long now) =>
        TermServices(account).OfType<JsonObject>().Any(row =>
            (int?)row["abilityID"] == ability && (long?)row["expireTime"] > now);

    internal bool CanPurchase(Account account, long now) => Kind switch
    {
        WarPaidKind.EpicDeluxe or WarPaidKind.LegendExtra => !OwnsAbility(account, Ability, now),
        WarPaidKind.LegendChest => CashBox(account) is { } box &&
            (int?)box["maxCashBox"] is > 0 and var maximum && (int?)box["cashBox"] >= maximum,
        _ => false,
    };

    internal void Activate(Account account, long now)
    {
        if (Kind == WarPaidKind.LegendChest)
        {
            if (!ChestReserved) ReserveChest(account);
            return;
        }
        ActivateAbility(account, Ability, 1, now);
    }

    internal static JsonObject ActivateAbility(Account account, int ability, int value, long now)
    {
        var terms = TermServices(account);
        if (terms.OfType<JsonObject>().FirstOrDefault(row =>
            (int?)row["abilityID"] == ability && (long?)row["expireTime"] > now) is { } active) return active;
        var term = new JsonObject
        {
            ["abilityID"] = ability, ["value"] = value, ["expireTime"] = 4_102_412_400L,
            ["rt"] = now, ["lut"] = now, ["uC"] = 0,
        };
        terms.Add(term);
        AccountProgressFragments.Save(account, "termServiceList", terms);
        return term;
    }

    internal static void ReserveChest(Account account)
    {
        var box = CashBox(account) ?? throw new InvalidDataException("Paid legend chest has no saved balance.");
        box["cashBox"] = 0;
        AccountProgressFragments.Save(account, "dynamicStoryInfo", box);
    }
}
