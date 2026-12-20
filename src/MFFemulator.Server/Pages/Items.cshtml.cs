using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Server.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MFFemulator.Server.Pages;

public sealed class ItemsModel(IAccountAdministration accounts, GameMasterService gameMaster, GameMasterDelivery delivery,
    ItemAudit audit, LocalRewardPool pool, RewardConfiguration probabilities, GameMasterEquipment equipment) : PageModel
{
    private const int PageSize = 25;
    public ItemAudit Audit => audit;
    public LocalRewardPool Pool => pool;
    public RewardProbabilityView? StoryPool => probabilities.Find($"item:{LocalRewardPool.Id}");
    public JsonResult OnGetAudit() => new(new
    {
        Index.ClientVersion, Index.SchemaVersion, Index.Source.BundleSha256, pool, StoryPool,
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
    public IReadOnlyList<GameMasterItemStack> Backpack { get; private set; } = [];
    public IReadOnlyDictionary<int, ItemDefinition> Definitions { get; } = gameMaster.Index.Items.ToDictionary(x => x.ItemId);
    public IReadOnlyDictionary<int, long> Quantities { get; private set; } = new Dictionary<int, long>();
    public ItemIndexContent Index => gameMaster.Index;
    public IReadOnlyList<string> Categories => gameMaster.Index.Categories;
    public EquipmentFamily? EquipmentFamily(int itemId) => equipment.Family(itemId);
    public GameMasterAccountState? State { get; private set; }
    public int[] UnknownDefinitions { get; private set; } = [];
    public long? SelectedAccountId { get; private set; }
    public string? Query { get; private set; }
    public string? Category { get; private set; }
    public string View { get; private set; } = "catalog";
    public int PageNumber { get; private set; }
    public int PageCount { get; private set; }
    public int MatchCount { get; private set; }
    [TempData] public string? Notice { get; set; }

    public async Task OnGetAsync(long? accountId, string? query, string? category,
        CancellationToken cancellationToken, string? view, int pageNumber = 1)
    {
        Accounts = await accounts.ListAsync(cancellationToken);
        SelectedAccountId = accountId ?? Accounts.FirstOrDefault()?.Id;
        Query = query?.Trim();
        Category = category;
        View = view is "inventory" or "resources" ? view : "catalog";
        if (SelectedAccountId is { } selected)
        {
            State = await gameMaster.ReadAccountAsync(selected, cancellationToken);
            if (State is not null)
            {
                UnknownDefinitions = Index.UnknownDefinitions(State.Items.Select(item => (item.ItemId, item.ItemType)));
                Quantities = State.Items.GroupBy(x => x.ItemId).ToDictionary(x => x.Key, x => x.Sum(row => row.Quantity));
            }
        }
        if (View == "resources") return;
        var matches = Index.Matches(Query, Category).ToArray();
        if (View == "inventory")
        {
            var ids = matches.Select(row => row.ItemId).ToHashSet();
            var inventory = State?.Items.Where(row => ids.Contains(row.ItemId) ||
                !Definitions.ContainsKey(row.ItemId) && string.IsNullOrEmpty(Category) &&
                (string.IsNullOrEmpty(Query) || row.ItemId.ToString().Contains(Query, StringComparison.Ordinal)))
                .OrderBy(row => row.ItemId).ThenBy(row => row.InstanceId).ToArray() ?? [];
            SetPage(inventory.Length, pageNumber);
            Backpack = inventory.Skip((PageNumber - 1) * PageSize).Take(PageSize).ToArray();
        }
        else
        {
            SetPage(matches.Length, pageNumber);
            Results = matches.Skip((PageNumber - 1) * PageSize).Take(PageSize).ToArray();
        }
    }

    private void SetPage(int matchCount, int pageNumber)
    {
        MatchCount = matchCount;
        PageCount = Math.Max(1, (matchCount + PageSize - 1) / PageSize);
        PageNumber = Math.Clamp(pageNumber, 1, PageCount);
    }

    public static string ResourceName(string key) => key switch
    {
        "gcoin" => "金币",
        "gcashFree" => "免费水晶",
        "gcashPay" => "付费水晶",
        "ge" => "体力",
        "gmaxE" => "体力上限",
        "gbp" => "助燃点",
        _ => key,
    };

    public Task<IActionResult> OnPostGrantAsync(long accountId, int generation, int itemId, string? query,
        string? category, CancellationToken cancellationToken, int quantity = 1, int pageNumber = 1) =>
        ExecuteAsync(async () =>
        {
            if (!ModelState.IsValid) throw new ArgumentException("请核对账号、物品编号和数量。");
            var route = await delivery.GrantAsync(accountId, generation, itemId, quantity, cancellationToken);
            var destination = route switch
            {
                GrantRoute.Instance => "背包",
                GrantRoute.Package => "邮箱的商品栏",
                _ => "邮箱",
            };
            return $"{Definitions[itemId].NameZh} ×{quantity} 已发至账号 #{accountId} 的{destination}。";
        }, accountId, query, category, "catalog", pageNumber);

    public async Task<IActionResult> OnPostAdjustItemAsync(long accountId, int itemId, long delta, int? generation,
        string? query, string? category, CancellationToken cancellationToken, string? view, int pageNumber = 1)
    {
        return await ExecuteAsync(async () =>
        {
            await gameMaster.AdjustItemAsync(accountId, itemId, delta, cancellationToken, generation);
            return $"账号 #{accountId} 的物品 {itemId} 已调整 {delta:+#;-#;0}。";
        }, accountId, query, category, view, pageNumber);
    }

    public async Task<IActionResult> OnPostAdjustBalanceAsync(long accountId, string resource, long delta, int? generation,
        string? query, string? category, CancellationToken cancellationToken)
    {
        return await ExecuteAsync(async () =>
        {
            var amount = await gameMaster.AdjustBalanceAsync(accountId, resource, delta, cancellationToken, generation);
            return $"账号 #{accountId} 的{ResourceName(resource)}已调整 {delta:+#;-#;0}，当前余额 {amount}。";
        }, accountId, query, category, "resources", 1);
    }

    private async Task<IActionResult> ExecuteAsync(Func<Task<string>> action, long accountId,
        string? query, string? category, string? view, int pageNumber)
    {
        try
        {
            Notice = await action();
        }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException or OverflowException)
        {
            Notice = $"未执行：{error.Message}";
        }
        return RedirectToPage(new { accountId, query, category, view, pageNumber });
    }
}
