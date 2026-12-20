using System.Globalization;
using MFFemulator.Game.Accounts;
using MFFemulator.Server.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MFFemulator.Server.Pages;

public sealed class ShopCatalogModel(LocalShopConfiguration configuration, TimeProvider clock) : PageModel
{
    public enum Publication { Default, Listed, Hidden }

    private const int PageSize = 50;
    public IReadOnlyList<ShopConfigurationEntry> Rows { get; private set; } = [];
    public ShopConfigurationEntry? Selected { get; private set; }
    public ShopConfigurationState Pending { get; private set; } = null!;
    public string? Query { get; private set; }
    public int? Category { get; private set; }
    public int PageNumber { get; private set; }
    public int PageCount { get; private set; }
    public int ResultCount { get; private set; }
    public IReadOnlyList<int> Categories { get; } = configuration.Entries.Values
        .Select(row => row.Category).Distinct().OrderBy(category => category == LocalShopConfiguration.DispatchCategory).ThenBy(category => category).ToArray();
    public string CatalogVersion => configuration.Catalog.Version;
    [TempData] public string? Notice { get; set; }

    public IActionResult OnGet(string? query, int? category, int? id, int pageNumber = 1)
    {
        Query = query?.Trim();
        Category = category;
        Pending = configuration.Pending();
        if (id is { } selected)
        {
            Selected = configuration.Entries.GetValueOrDefault(selected);
            if (Selected is null) return NotFound();
        }

        var matches = configuration.Entries.Values.Where(row => (Category is null || row.Category == Category) &&
            (string.IsNullOrEmpty(Query) || row.Id.ToString(CultureInfo.InvariantCulture) == Query ||
                row.RewardId.ToString(CultureInfo.InvariantCulture) == Query ||
                row.Name.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                row.Icon.Contains(Query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(row => row.Category == LocalShopConfiguration.DispatchCategory)
            .ThenBy(row => row.Category).ThenBy(row => row.Id).ToArray();
        ResultCount = matches.Length;
        PageCount = Math.Max(1, (ResultCount + PageSize - 1) / PageSize);
        PageNumber = Math.Clamp(pageNumber, 1, PageCount);
        Rows = matches.Skip((PageNumber - 1) * PageSize).Take(PageSize).ToArray();
        return Page();
    }

    public IActionResult OnPostListing(int id, string revision, Publication publication, string? query, int? category, int pageNumber)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(publication)) return BadRequest();
        return Save(id, query, category, pageNumber, () => configuration.SetListing(id, revision, publication switch
        {
            Publication.Listed => true,
            Publication.Hidden => false,
            _ => null,
        }));
    }

    public IActionResult OnPostPackage(int id, string revision, string? contents, bool restore,
        string? query, int? category, int pageNumber)
    {
        if (!ModelState.IsValid) return BadRequest();
        return Save(id, query, category, pageNumber,
            () => configuration.SetContents(id, revision, restore ? null : ParsePackage(contents)));
    }

    public Publication Configured(int id) => Pending.Goods.GetValueOrDefault(id)?.Listed switch
    {
        true => Publication.Listed,
        false => Publication.Hidden,
        _ => Publication.Default,
    };

    public bool IsOpen(ShopConfigurationEntry row) => configuration.Active.Goods.GetValueOrDefault(row.Id)?.Listed
        ?? row.IsOpen(clock.GetUtcNow().ToUnixTimeSeconds());

    public string SellingStatus(ShopConfigurationEntry row) => row.Category == LocalShopConfiguration.DispatchCategory
        ? (IsOpen(row) ? "可轮换" : "已下架")
        : (IsOpen(row) ? "在售" : "未在售");

    public IReadOnlyList<ShopReward> Contents(ShopConfigurationEntry row, bool saved) =>
        (saved ? Pending : configuration.Active).Goods.GetValueOrDefault(row.Id)?.Contents ?? row.Package ?? [];

    public bool HasPendingEdit(ShopConfigurationEntry row) =>
        Pending.Goods.GetValueOrDefault(row.Id)?.Listed != configuration.Active.Goods.GetValueOrDefault(row.Id)?.Listed ||
        !Contents(row, saved: false).SequenceEqual(Contents(row, saved: true));

    public string RewardName(ShopReward reward) => configuration.RewardName(reward);
    public static string CategoryName(int category) =>
        category == LocalShopConfiguration.DispatchCategory ? "派遣商店" : category.ToString(CultureInfo.InvariantCulture);
    public static string FormatPackage(IEnumerable<ShopReward> lines) =>
        string.Join('\n', lines.Select(line => FormattableString.Invariant($"{line.Type}, {line.Value}, {line.Quantity}")));

    public static string FormatDate(long value) => value switch
    {
        0 => "—",
        >= 4_102_412_400 => "长期",
        _ => DateTimeOffset.FromUnixTimeSeconds(value).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
    };

    public static string Label(Publication publication) => publication switch
    {
        Publication.Listed => "持续上架",
        Publication.Hidden => "下架",
        _ => "按原销售期",
    };

    private IActionResult Save(int id, string? query, int? category, int pageNumber, Action edit)
    {
        try
        {
            edit();
            Notice = "配置已保存。重启本地服务后生效。";
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        {
            Notice = $"未保存。{error.Message}";
        }
        return RedirectToPage(new { id, query, category, pageNumber });
    }

    private static IReadOnlyList<ShopReward> ParsePackage(string? text)
    {
        var lines = (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new List<ShopReward>(lines.Length);
        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            var values = line.Replace('，', ',').Split(',', StringSplitOptions.TrimEntries);
            if (values.Length != 3 || !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var type) ||
                !int.TryParse(values[1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                !int.TryParse(values[2], NumberStyles.None, CultureInfo.InvariantCulture, out var quantity))
                throw new ArgumentException($"第 {index + 1} 行应填写数字类型、编号和数量。");
            result.Add(new(type, value, quantity));
        }
        return result;
    }
}
