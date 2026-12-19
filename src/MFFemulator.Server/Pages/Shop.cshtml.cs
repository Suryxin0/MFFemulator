using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MFFemulator.Server.Pages;

public sealed class ShopModel(AccountAdministration accounts) : PageModel
{
    public Account? Selected { get; private set; }
    public long Balance { get; private set; }
    public Guid RequestId { get; private set; }
    [TempData] public string? Notice { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Selected = await accounts.LoadSelectedShopAccountAsync(cancellationToken);
        if (Selected is null) return;
        RequestId = Guid.NewGuid();
        Balance = ShopPoints.Balance(Selected);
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

    public static string FormatPoints(long minor) => (minor / 100m).ToString("0.00", CultureInfo.InvariantCulture);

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
