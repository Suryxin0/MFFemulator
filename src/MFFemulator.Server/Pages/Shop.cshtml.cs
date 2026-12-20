using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Shadowland;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MFFemulator.Server.Pages;

public sealed class ShopModel(AccountAdministration accounts, ShadowlandContent shadowland, TimeProvider clock) : PageModel
{
    public Account? Selected { get; private set; }
    public long Balance { get; private set; }
    public Guid RequestId { get; private set; }
    public long Crystals { get; private set; }
    public ShadowlandTokenBenefit? ShadowlandBenefit => shadowland.TokenBenefit;
    public int ShadowlandRegularFloors => shadowland.LastRegularFloor;
    public long? ShadowlandExpiry { get; private set; }
    [TempData] public string? Notice { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Selected = await accounts.LoadSelectedShopAccountAsync(cancellationToken);
        if (Selected is null) return;
        RequestId = Guid.NewGuid();
        Balance = ShopPoints.Balance(Selected);
        Crystals = Selected.Balances.Where(balance => balance.Resource is "gcashFree" or "gcashPay").Sum(balance => balance.Amount);
        if (ShadowlandBenefit is { } benefit)
            ShadowlandExpiry = ShadowlandTokenOffer.ActiveExpiry(Selected, benefit, clock.GetUtcNow().ToUnixTimeSeconds());
    }

    public async Task<IActionResult> OnPostSetPointsAsync(long accountId, int generation, string amount, Guid requestId,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || requestId == Guid.Empty || !TryParsePoints(amount, out var minor)) return BadRequest();
        var result = await accounts.ExecuteSelectedManagementAsync<JsonObject>(accountId, generation, "shop.local.set-points",
            async (account, receipts, _, token) =>
            {
                var key = $"local-shop:set-points:{requestId:N}";
                if (await receipts.FindAsync(key, token) is { } saved)
                    return new(JsonNode.Parse(saved.ValueJson)!.AsObject(), "");
                var receipt = new JsonObject { ["before"] = ShopPoints.Balance(account), ["balance"] = minor };
                ShopPoints.SetBalance(account, minor);
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = receipt.ToJsonString() });
                return new(receipt, receipt.ToJsonString());
            }, cancellationToken);
        Notice = result is null ? "当前账号已变化。请核对页面后重试。"
            : $"积分余额已设为 {FormatPoints((long)result["balance"]!)}。重新登录游戏后可看到新余额。";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostBuyShadowlandAsync(long accountId, int generation, Guid requestId,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || requestId == Guid.Empty || ShadowlandBenefit is not { } benefit) return BadRequest();
        var result = await accounts.ExecuteSelectedManagementAsync<ShadowlandTokenPurchase>(accountId, generation,
            "shop.local.buy-shadowland-token", (account, receipts, now, token) =>
                ShadowlandTokenOffer.PurchaseAsync(account, receipts, benefit, now, requestId, token), cancellationToken);
        Notice = result is null ? "购买未完成。请核对所选账号和水晶余额。"
            : $"神盾局的援助有效至 {FormatExpiry(result.ExpiresAt)}。重新登录游戏可查看权益。";
        return RedirectToPage();
    }

    public static string FormatPoints(long minor) => (minor / 100m).ToString("0.00", CultureInfo.InvariantCulture);
    public static string FormatExpiry(long value) => DateTimeOffset.FromUnixTimeSeconds(value)
        .ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static bool TryParsePoints(string input, out long minor)
    {
        minor = 0;
        if (!decimal.TryParse(input, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
            value < 0 || value > int.MaxValue / 100m) return false;
        var scaled = value * 100m;
        if (decimal.Truncate(scaled) != scaled) return false;
        minor = (long)scaled;
        return true;
    }
}
