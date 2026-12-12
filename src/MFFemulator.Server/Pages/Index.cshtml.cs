using MFFemulator.Game.Accounts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MFFemulator.Server.Pages;

public sealed class IndexModel(IAccountAdministration accounts, AccountTemplate template) : PageModel
{
    public IReadOnlyList<AccountSummary> Accounts { get; private set; } = [];
    public AccountTemplate Template => template;
    [TempData] public string? Notice { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Accounts = await accounts.ListAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostCreateAsync(string label, CancellationToken cancellationToken)
    {
        return await ExecuteAsync(async () =>
        {
            await accounts.CreateAsync(label, cancellationToken);
            return "账号已创建。选择后重新启动游戏并登录。";
        }, cancellationToken);
    }

    public async Task<IActionResult> OnPostRenameAsync(long accountId, string label, CancellationToken cancellationToken)
    {
        return await ExecuteAsync(async () =>
        {
            await accounts.RenameAsync(accountId, label, cancellationToken);
            return "管理备注已保存。";
        }, cancellationToken);
    }

    public async Task<IActionResult> OnPostSelectAsync(long accountId, CancellationToken cancellationToken)
    {
        return await ExecuteAsync(async () =>
        {
            await accounts.SelectAsync(accountId, cancellationToken);
            return "已选择账号。重新启动游戏后登录生效。";
        }, cancellationToken);
    }

    public async Task<IActionResult> OnPostResetAsync(long accountId, bool confirmed, CancellationToken cancellationToken)
    {
        if (!confirmed)
        {
            ModelState.AddModelError(string.Empty, "请勾选重置确认。");
            await OnGetAsync(cancellationToken);
            return Page();
        }
        return await ExecuteAsync(async () =>
        {
            var backup = await accounts.ResetAsync(accountId, cancellationToken);
            return $"账号已重置。备份文件为 {Path.GetFileName(backup)}。";
        }, cancellationToken);
    }

    private async Task<IActionResult> ExecuteAsync(Func<Task<string>> operation, CancellationToken cancellationToken)
    {
        try
        {
            Notice = await operation();
            return RedirectToPage();
        }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException)
        {
            ModelState.AddModelError(string.Empty, error.Message);
            await OnGetAsync(cancellationToken);
            return Page();
        }
    }
}
