using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Alliance;

public sealed record AllianceExperienceTerm(int Group, int Effect, int Duration, int MultiplierPercent)
{
    private const int HeroGroup = 50010;
    private const int ShieldGroup = 50011;

    public bool IsValid() => (Group, Effect) is (HeroGroup, 10000) or (ShieldGroup, 10003) &&
        Duration > 0 && MultiplierPercent > 0;

    public static long AddBattleBonus(Account account, long experience, long now, bool shield = false)
    {
        var term = Latest(account, shield ? ShieldGroup : HeroGroup);
        if (experience <= 0 || (long?)term?["expireTime"] is not long expires || expires <= now)
            return experience;
        var bonus = (int?)term!["localBattleExperienceBonus"] ?? 100;
        return checked(experience + checked(experience * bonus) / 100);
    }

    internal static JsonObject? Latest(Account account, int group) => Latest(WarPaidEntitlement.TermServices(account), group);

    internal JsonObject Extend(Account account, long now, int count)
    {
        var terms = WarPaidEntitlement.TermServices(account);
        var current = Latest(terms, Group);
        var expires = checked(Math.Max(now, (long?)current?["expireTime"] ?? 0) + (long)Duration * count);
        if (current is null)
        {
            current = new JsonObject { ["abilityID"] = Group, ["value"] = 1, ["rt"] = now, ["lut"] = now, ["uC"] = 0 };
            terms.Add(current);
        }
        current["expireTime"] = expires;
        current["localBattleExperienceBonus"] = MultiplierPercent;
        AccountProgressFragments.Save(account, "termServiceList", terms);
        return current;
    }

    private static JsonObject? Latest(JsonArray terms, int group) => terms.OfType<JsonObject>()
        .Where(term => (int?)term["abilityID"] == group && (long?)term["expireTime"] is not null)
        .MaxBy(term => (long)term["expireTime"]!);
}
