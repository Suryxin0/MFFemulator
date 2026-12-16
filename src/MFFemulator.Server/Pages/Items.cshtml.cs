using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MFFemulator.Server.Pages;

public sealed class ItemsModel(IAccountAdministration accounts, GameMasterService gameMaster) : PageModel
{
    public IReadOnlyList<AccountSummary> Accounts { get; private set; } = [];
    public IReadOnlyList<ItemDefinition> Results { get; private set; } = [];
    public ItemIndexContent Index => gameMaster.Index;
    public IReadOnlyList<string> Categories => gameMaster.Index.Categories;
    public GameMasterAccountState? State { get; private set; }
    public long? SelectedAccountId { get; private set; }
    public string? Query { get; private set; }
    public string? Category { get; private set; }
    [TempData] public string? Notice { get; set; }

    public async Task OnGetAsync(long? accountId, string? query, string? category,
        CancellationToken cancellationToken)
    {
        Accounts = await accounts.ListAsync(cancellationToken);
        SelectedAccountId = accountId ?? Accounts.FirstOrDefault()?.Id;
        Query = query?.Trim();
        Category = category;
        Results = gameMaster.Index.Search(Query, Category);
        if (SelectedAccountId is { } selected)
            State = await gameMaster.ReadAccountAsync(selected, cancellationToken);
    }

    public async Task<IActionResult> OnPostAdjustItemAsync(long accountId, int itemId, long delta,
        string? query, string? category, CancellationToken cancellationToken)
    {
        return await ExecuteAsync(async () =>
        {
            await gameMaster.AdjustItemAsync(accountId, itemId, delta, cancellationToken);
            return $"物品 {itemId} 已调整 {delta:+#;-#;0}。";
        }, accountId, query, category, cancellationToken);
    }

    public async Task<IActionResult> OnPostAdjustBalanceAsync(long accountId, string resource, long delta,
        string? query, string? category, CancellationToken cancellationToken)
    {
        return await ExecuteAsync(async () =>
        {
            var amount = await gameMaster.AdjustBalanceAsync(accountId, resource, delta, cancellationToken);
            return $"{resource} 已调整 {delta:+#;-#;0}，当前余额 {amount}。";
        }, accountId, query, category, cancellationToken);
    }

    private async Task<IActionResult> ExecuteAsync(Func<Task<string>> action, long accountId,
        string? query, string? category, CancellationToken cancellationToken)
    {
        try
        {
            Notice = await action();
        }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException or OverflowException)
        {
            Notice = $"未执行：{error.Message}";
        }
        return RedirectToPage(new { accountId, query, category });
    }
}
