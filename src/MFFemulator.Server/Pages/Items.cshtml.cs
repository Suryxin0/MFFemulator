using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Server.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MFFemulator.Server.Pages;

public sealed class ItemsModel(IAccountAdministration accounts, GameMasterService gameMaster, GameMasterDelivery delivery,
    ItemAudit audit, LocalRewardPool pool) : PageModel
{
    public ItemAudit Audit => audit;
    public LocalRewardPool Pool => pool;
    public JsonResult OnGetAudit() => new(new
    {
        Index.ClientVersion, Index.SchemaVersion, Index.Source.BundleSha256, pool,
        audit.Issues, Count = audit.Rows.Count,
        WithSource = audit.Rows.Values.Count(x => x.Sources.Length != 0),
        WithUse = audit.Rows.Values.Count(x => x.Uses.Length != 0),
        WithEarnedEvidence = audit.Rows.Values.Count(x => x.Earned != null),
        WithUseEvidence = audit.Rows.Values.Count(x => x.Used != null),
        ByType = Index.Items.GroupBy(i => i.ItemType).OrderBy(g => g.Key).Select(g => new
        {
            ItemType = g.Key, Count = g.Count(), WithSource = g.Count(i => audit.Rows[i.ItemId].Sources.Length > 0),
            WithUse = g.Count(i => audit.Rows[i.ItemId].Uses.Length > 0),
            WithGrant = g.Count(i => audit.Rows[i.ItemId].Grant != GrantRoute.None)
        }),
        WithTestReference = audit.Rows.Values.Count(x => x.Automated != null),
        WithDeviceReference = audit.Rows.Values.Count(x => x.Device != null),
        Entries = Index.Items.OrderBy(i => i.ItemId).Select(i => new
        {
            i.ItemId, i.NameZh, i.Category, i.Grade, i.ItemType, i.TypeName, i.TypeAliases, i.UseValue, i.MaxStack,
            i.StorageSemantics, i.StackSemantics, Route = audit.Rows[i.ItemId].Grant.ToString(), Usage = audit.Rows[i.ItemId]
        })
    });
    public IReadOnlyList<AccountSummary> Accounts { get; private set; } = [];
    public IReadOnlyList<ItemDefinition> Results { get; private set; } = [];
    public ItemIndexContent Index => gameMaster.Index;
    public IReadOnlyList<string> Categories => gameMaster.Index.Categories;
    public GameMasterAccountState? State { get; private set; }
    public int[] UnknownDefinitions { get; private set; } = [];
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
        {
            State = await gameMaster.ReadAccountAsync(selected, cancellationToken);
            if (State is not null)
                UnknownDefinitions = Index.UnknownDefinitions(State.Items.Select(item => (item.ItemId, item.ItemType)));
        }
    }

    public Task<IActionResult> OnPostGrantAsync(long accountId, int generation, int itemId, string? query,
        string? category, CancellationToken cancellationToken) =>
        ExecuteAsync(async () =>
        {
            var route = await delivery.GrantAsync(accountId, generation, itemId, cancellationToken);
            var destination = route == GrantRoute.Instance ? "背包" : "邮箱";
            return $"账号 #{accountId} 的物品 {itemId} ×1 已发至{destination}。";
        }, accountId, query, category, cancellationToken);

    public async Task<IActionResult> OnPostAdjustItemAsync(long accountId, int itemId, long delta, int? generation,
        string? query, string? category, CancellationToken cancellationToken)
    {
        return await ExecuteAsync(async () =>
        {
            await gameMaster.AdjustItemAsync(accountId, itemId, delta, cancellationToken, generation);
            return $"账号 #{accountId} 的物品 {itemId} 已调整 {delta:+#;-#;0}。";
        }, accountId, query, category, cancellationToken);
    }

    public async Task<IActionResult> OnPostAdjustBalanceAsync(long accountId, string resource, long delta, int? generation,
        string? query, string? category, CancellationToken cancellationToken)
    {
        return await ExecuteAsync(async () =>
        {
            var amount = await gameMaster.AdjustBalanceAsync(accountId, resource, delta, cancellationToken, generation);
            return $"账号 #{accountId} 的 {resource} 已调整 {delta:+#;-#;0}，当前余额 {amount}。";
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
