using System.Globalization;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Server.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MFFemulator.Server.Pages;

public sealed class EquipmentModel(IAccountAdministration accounts, GameMasterEquipment equipment, EquipmentLabels labels)
    : PageModel
{
    private const int PageSize = 20;
    public static IReadOnlyDictionary<EquipmentFamily, string> Families { get; } = new Dictionary<EquipmentFamily, string>
    {
        [EquipmentFamily.Iso8] = "宇宙能源",
        [EquipmentFamily.Special] = "特殊装备与 C.T.P.",
        [EquipmentFamily.Card] = "漫画卡片",
        [EquipmentFamily.Artifact] = "神器",
        [EquipmentFamily.Uru] = "乌鲁与奥丁的祝福",
        [EquipmentFamily.Sword] = "刀剑",
        [EquipmentFamily.Jarvis] = "J.A.R.V.I.S. 芯片",
    };

    public EquipmentLabels Labels => labels;
    public IReadOnlyList<AccountSummary> Accounts { get; private set; } = [];
    public AccountSummary? SelectedAccount { get; private set; }
    public EquipmentFamily Family { get; private set; }
    public string Query { get; private set; } = "";
    public int PageNumber { get; private set; }
    public int PageCount { get; private set; }
    public int MatchCount { get; private set; }
    public IReadOnlyList<ItemDefinition> Results { get; private set; } = [];
    public EquipmentDesign? Design { get; private set; }
    public IReadOnlyList<EquipmentEntry> Attempt { get; private set; } = [];
    public int Quantity { get; private set; } = 1;
    public string? Error { get; private set; }
    [TempData] public string? Notice { get; set; }

    public Task OnGetAsync(long? accountId, EquipmentFamily family, string? query, int? itemId, int? level, int? primary,
        CancellationToken token, int pageNumber = 1) =>
        LoadAsync(accountId, family, query, itemId, level, primary, pageNumber, token);

    public async Task<IActionResult> OnPostSendAsync(long accountId, int generation, EquipmentFamily family, string? query,
        int itemId, int level, int? primary, int quantity, EquipmentEntry[]? picks,
        CancellationToken token, int pageNumber = 1)
    {
        await LoadAsync(accountId, family, query, itemId, level, primary, pageNumber, token);
        picks ??= [];
        Attempt = picks;
        Quantity = quantity;
        try
        {
            if (!ModelState.IsValid || Design is not { } design || design.Slots.Count != picks.Length)
                throw new ArgumentException("请核对账号、词条和数量。");
            var configured = picks.Select((pick, i) => Parse(design.Slots[i], pick)).ToArray();
            await equipment.SendAsync(accountId, generation, itemId, level, primary, quantity, configured, token);
            Notice = $"{ItemName(design.Item)} ×{quantity} 已发送到账号 #{accountId} 的邮箱。";
            return RedirectToPage(new { accountId, family, query, itemId, level, primary, pageNumber });
        }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException or OverflowException)
        {
            Error = error.Message;
            return Page();
        }
    }

    private async Task LoadAsync(long? accountId, EquipmentFamily family, string? query,
        int? itemId, int? level, int? primary, int pageNumber, CancellationToken token)
    {
        Accounts = await accounts.ListAsync(token);
        SelectedAccount = accountId is null ? Accounts.FirstOrDefault() : Accounts.SingleOrDefault(row => row.Id == accountId);
        Family = itemId is { } id && equipment.Family(id) is { } itemFamily ? itemFamily :
            Families.ContainsKey(family) ? family : EquipmentFamily.Iso8;
        Query = query?.Trim() ?? "";
        var matches = equipment.Items(Family).Where(item => Query.Length == 0 ||
            ItemName(item).Contains(Query, StringComparison.OrdinalIgnoreCase) ||
            item.ItemId.ToString(CultureInfo.InvariantCulture).Contains(Query, StringComparison.Ordinal))
            .OrderByDescending(item => item.ItemId.ToString(CultureInfo.InvariantCulture) == Query)
            .ThenBy(item => item.ItemId).ToArray();
        MatchCount = matches.Length;
        PageCount = Math.Max(1, (MatchCount + PageSize - 1) / PageSize);
        PageNumber = Math.Clamp(pageNumber, 1, PageCount);
        Results = matches.Skip((PageNumber - 1) * PageSize).Take(PageSize).ToArray();
        if (itemId is { } selected) Design = equipment.Design(selected, level, primary);
    }

    public string ItemName(ItemDefinition item) => Family switch
    {
        EquipmentFamily.Card when item.Grade > 6 => $"{item.NameZh} · 精工 {item.Grade - 6} 槽",
        EquipmentFamily.Card or EquipmentFamily.Artifact or EquipmentFamily.Iso8 when item.Grade > 0 => $"{item.NameZh} · {item.Grade}★",
        _ => item.NameZh,
    };

    private EquipmentPick Parse(EquipmentChoice[] choices, EquipmentEntry entry)
    {
        if (entry.Choice < 0 || entry.Choice >= choices.Length)
            throw new ArgumentException("请选择有效的装备词条。");
        if (string.IsNullOrWhiteSpace(entry.Value)) return new(entry.Choice, null, entry.Color);
        var choice = choices[entry.Choice];
        var scale = labels.Scale(choice.Ability);
        if (!decimal.TryParse(entry.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
            value < 0 || value > int.MaxValue / (decimal)scale || value * scale != decimal.Truncate(value * scale))
            throw new ArgumentException($"请按页面显示的单位输入数值（{labels.Unit(choice.Ability)}）。");
        return new(entry.Choice, (int)(value * scale), entry.Color);
    }
}

public sealed class EquipmentEntry
{
    public int Choice { get; set; }
    public string? Value { get; set; }
    public int Color { get; set; }
}
