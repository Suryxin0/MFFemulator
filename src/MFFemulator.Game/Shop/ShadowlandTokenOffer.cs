using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Shadowland;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record ShadowlandTokenPurchase(long ExpiresAt);

public static class ShadowlandTokenOffer
{
    public const int CrystalPrice = 300;
    public const int DurationDays = 21;
    private const long DurationSeconds = DurationDays * 86_400L;

    public static long? ActiveExpiry(Account account, ShadowlandTokenBenefit benefit, long now) =>
        (long?)ActiveTerm(WarPaidEntitlement.TermServices(account), benefit.Ability, now)?["expireTime"];

    public static async Task<GameMasterMutation<ShadowlandTokenPurchase>?> PurchaseAsync(Account account,
        IHeroGrowthReceiptStore receipts, ShadowlandTokenBenefit benefit, long now, Guid requestId, CancellationToken token)
    {
        var key = $"local-shop:shadowland-token:{requestId:N}";
        if (await receipts.FindAsync(key, token) is { } saved)
            return new(JsonSerializer.Deserialize<ShadowlandTokenPurchase>(saved.ValueJson)!, "");
        if (!CurrencyChanges.TrySpendCrystals(account, CrystalPrice)) return null;

        var terms = WarPaidEntitlement.TermServices(account);
        var active = ActiveTerm(terms, benefit.Ability, now);
        var expiresAt = checked(((long?)active?["expireTime"] ?? now) + DurationSeconds);
        if (active is null)
            terms.Add(new JsonObject
            {
                ["abilityID"] = benefit.Ability, ["value"] = 1, ["expireTime"] = expiresAt,
                ["rt"] = now, ["lut"] = now, ["uC"] = 0,
            });
        else active["expireTime"] = expiresAt;
        AccountProgressFragments.Save(account, "termServiceList", terms);

        var purchase = new ShadowlandTokenPurchase(expiresAt);
        var receipt = JsonSerializer.Serialize(purchase);
        receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = receipt });
        return new(purchase, $"{{\"crystals\":{CrystalPrice}}}");
    }

    private static JsonObject? ActiveTerm(JsonArray terms, int ability, long now) => terms.OfType<JsonObject>()
        .Where(row => (int?)row["abilityID"] == ability && (long?)row["expireTime"] > now)
        .MaxBy(row => (long)row["expireTime"]!);
}
