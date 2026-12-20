using System.Globalization;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Server.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MFFemulator.Server.Pages;

[RequestFormLimits(ValueCountLimit = 4096)]
public sealed class RewardsModel(RewardConfiguration configuration, ItemIndexContent items,
    ILogger<RewardsModel> logger, EquipmentLabels labels) : PageModel
{
    private const int PageSize = 40;
    private readonly Dictionary<int, string> names = items.Items.ToDictionary(row => row.ItemId, row => row.NameZh);
    public RewardProbabilityView? Selected { get; private set; }
    public IReadOnlyList<RewardProbabilityPool> Pools { get; private set; } = [];
    public IReadOnlyDictionary<string, RewardProbabilityStatus> Statuses { get; private set; } =
        new Dictionary<string, RewardProbabilityStatus>();
    public string[] Groups { get; private set; } = [];
    public int Total { get; private set; }
    public int Pending { get; private set; }
    public int MatchCount { get; private set; }
    public int PageNumber { get; private set; }
    public int PageCount { get; private set; }
    public string Query { get; private set; } = "";
    public string Group { get; private set; } = "";
    public int[]? Attempt { get; private set; }
    public string? Error { get; private set; }
    [TempData] public string? Notice { get; set; }

    public IActionResult OnGet(string? pool, string? query, string? group, int pageNumber = 1)
    {
        Load(pool, query, group, pageNumber);
        return pool is not null && Selected is null ? NotFound() : Page();
    }

    public IActionResult OnPostSave(string pool, string editVersion, int[] weights) =>
        Change(pool, editVersion, weights);

    public IActionResult OnPostRestore(string pool, string editVersion) => Change(pool, editVersion, null);

    private IActionResult Change(string pool, string editVersion, int[]? weights)
    {
        Load(pool, null, null, 1);
        if (Selected is null) return NotFound();
        if (!ModelState.IsValid)
        {
            Error = "请为每行填写有效的整数权重。";
            return Page();
        }
        try
        {
            Error = configuration.Update(pool, editVersion, weights);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Saving reward configuration failed.");
            Error = "无法写入服务器配置目录。请检查目录权限和文件状态后重试。";
        }
        if (Error is not null)
        {
            Attempt = weights?.Length == Selected.Saved.Count ? weights : null;
            return Page();
        }
        Notice = "已保存。服务器重启时加载这个配置。";
        return RedirectToPage(new { pool });
    }

    private void Load(string? pool, string? query, string? group, int pageNumber)
    {
        Query = query?.Trim() ?? "";
        Group = group ?? "";
        var all = configuration.Definitions();
        Total = all.Count;
        Statuses = configuration.EditedStatuses();
        Pending = Statuses.Values.Count(row => row.Pending);
        Selected = pool is null ? null : configuration.Find(pool);
        if (Selected is not null) return;
        Groups = all.Select(row => row.Group).Distinct().ToArray();
        var matched = all.Where(row => (Group.Length == 0 || row.Group == Group) &&
            (Query.Length == 0 || row.Key.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                PoolName(row).Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                names.GetValueOrDefault(row.Id)?.Contains(Query, StringComparison.OrdinalIgnoreCase) == true ||
                row.Default.Any(choice => RowName(row, choice).Contains(Query, StringComparison.OrdinalIgnoreCase)))).ToArray();
        MatchCount = matched.Length;
        PageCount = Math.Max(1, (MatchCount + PageSize - 1) / PageSize);
        PageNumber = Math.Clamp(pageNumber, 1, PageCount);
        Pools = matched.Skip((PageNumber - 1) * PageSize).Take(PageSize).ToArray();
    }

    public string PoolName(RewardProbabilityPool pool)
    {
        if (pool.Key.StartsWith("iso8.set:", StringComparison.Ordinal) &&
            labels.IsoSets.TryGetValue(pool.Id, out var name))
            return $"宇宙能源套装转换 · 当前套装：{name}";
        return pool.Key.StartsWith("item:", StringComparison.Ordinal) || pool.Key.StartsWith("mail:", StringComparison.Ordinal) ||
            pool.Key.StartsWith("emblem:", StringComparison.Ordinal)
            ? names.GetValueOrDefault(pool.Id) ?? pool.Group : pool.Group;
    }

    public string RowName(RewardProbabilityPool pool, RewardProbabilityRow row)
    {
        if (labels.ProbabilityLabel(pool, row) is { } localized) return localized;
        if (row.Type == 100)
        {
            var name = names.GetValueOrDefault(row.Value);
            if (row.Label is null) return name ?? "物品";
            return name is null ? row.Label : $"{name} · {row.Label}";
        }
        return row.Label ?? row.Type switch
        {
            2 => "体力", 3 => "金币", 4 => "水晶", 5 => "好友点数", 6 => "代币", 14 => "付费水晶",
            28 => "助燃点", 200 => "英雄", 300 => "随机补给", 307 => "自选补给", 999 => "神盾局经验",
            _ => $"类型 {row.Type}",
        };
    }

    public string RowAmount(RewardProbabilityRow row) => labels.ProbabilityAmount(row);

    public static string Percent(int weight, int scale) =>
        (100m * weight / scale).ToString("0.####", CultureInfo.InvariantCulture) + "%";
}
