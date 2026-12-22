using System.Text.Json.Nodes;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record PassShopEntitlement(int Ability, long Starts, long Ends, int UnlockStage, int UnlockLevel = 0,
    int RequiredAbility = 0)
{
    internal bool CanPurchase(Account account, long now) => Starts <= now && now < Ends &&
        StoryClearProgress.HasCleared(StoryClearProgress.Project(account), UnlockStage) &&
        (UnlockLevel == 0 || (int?)AccountProgressFragments.Read(account, "accountInfo")?["sLv"] >= UnlockLevel) &&
        !WarPaidEntitlement.OwnsAbility(account, Ability, now) &&
        (RequiredAbility == 0 || WarPaidEntitlement.OwnsAbility(account, RequiredAbility, now));

    internal JsonObject Activate(Account account, long now)
    {
        var terms = WarPaidEntitlement.TermServices(account);
        var term = new JsonObject
        {
            ["abilityID"] = Ability, ["value"] = 1, ["expireTime"] = Ends,
            ["rt"] = now, ["lut"] = now, ["uC"] = 0,
        };
        terms.Add(term);
        TermSubscription.Save(account, terms);
        return term;
    }

    internal JsonObject? Current(Account account, long now) =>
        now < Ends ? TermSubscription.Latest(WarPaidEntitlement.TermServices(account), Ability) : null;
}
