using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Inventory;

public sealed class RewardInventory(ItemIndexContent inventory, Iso8Service iso8, SpecialEquipmentService special,
    ArtifactService artifacts, ComicCardService cards, ShieldProgression shield, ItemPackageContent? packages = null,
    IReadOnlySet<int>? iconItems = null)
{
    private readonly Dictionary<int, ItemDefinition> definitions = inventory.Items.ToDictionary(x => x.ItemId);

    internal int ItemType(int id) => definitions.GetValueOrDefault(id)?.ItemType ?? 0;

    internal bool SupportsEquipmentSnapshot(int id) => definitions.GetValueOrDefault(id) is { MaxStack: 1 } item &&
        (IsEquipment(id) || item.ItemType == SwordService.ItemType);

    internal IReadOnlyList<AccountItem> GrantEquipment(Account account, int id, int quantity, JsonObject details)
    {
        if (!SupportsEquipmentSnapshot(id)) throw new InvalidDataException("Unsupported equipment snapshot.");
        var rows = InventoryChanges.Add(account, id, definitions[id].ItemType, 1, quantity);
        var saved = details.ToJsonString();
        foreach (var row in rows) row.DetailsJson = saved;
        return rows;
    }

    internal bool IsEquipment(int id)
    {
        var type = ItemType(id);
        return type is ComicCardService.ItemType or SpecialEquipmentService.InventoryType or ArtifactService.ItemType
            or 122 or 602 || Iso8Service.IsIso8(type);
    }

    public bool CanAdd(int itemId) => definitions.TryGetValue(itemId, out var item) &&
        (CanAddOrdinary(item) || ContainerRewards(itemId) is not null);

    // Reward generation is independent of the administrator's list of editable stacks.
    internal static bool IsPlainReward(ItemDefinition item) => item.MaxStack > 1 &&
        item.ItemType is 9 or 10 or 12 or >= 100 and <= 103 or >= 107 and <= 139 or 301 or 302 or 303
            or >= 308 and <= 311 or >= 314 and <= 323 or >= 325 and <= 353 or >= 360 and <= 363 or 601;

    private bool CanAddOrdinary(ItemDefinition item) => SupportsOrdinaryItem(item, iconItems);

    public static bool SupportsOrdinaryItem(ItemDefinition item, IReadOnlySet<int>? iconItems = null) =>
        IsPlainReward(item) || IsUncappedEventToken(item) ||
        item.ItemType is 122 or 602 or Iso8Service.IndividualEnhancementMaterialType or
            PowerSavingThemeService.ItemType or LobbyThemeService.ItemType or SpecialEquipmentService.InventoryType
            or ArtifactService.ItemType or ComicCardService.ItemType || Iso8Service.IsIso8(item.ItemType) ||
            item.ItemType == PlayerProfileService.NicknameTicketType && PlayerProfileService.IsNicknameTicket(item.ItemId) ||
            item.ItemType == SpecialIconService.ItemType && iconItems?.Contains(item.ItemId) == true;

    private static bool IsUncappedEventToken(ItemDefinition item) =>
        item.ItemType == EventTokenArchiveService.TokenItemType && item.MaxStack == 0;

    public bool CanGrantFixed(int type, int value) =>
        CurrencyChanges.RewardResource(type) is not null || type == 100 && CanAdd(value) ||
        type == ShieldProgression.RewardType && value == 0;

    public bool CanResolve(ShopReward reward) => reward.Quantity > 0 &&
        (reward.Type == 300 ? HasFixedDraw(reward.Value) : CanGrantFixed(reward.Type, reward.Value));

    internal IReadOnlyList<ShopReward>? ContainerRewards(int itemId)
    {
        if (definitions.TryGetValue(itemId, out var charge) && charge.ItemType is 350 or 351 && charge.UseValue > 0)
            return [new ShopReward(charge.ItemType == 350 ? 2 : 28, 0, charge.UseValue)];
        if (packages is null || packages.NonInventoryDraws.ContainsKey(itemId) ||
            !definitions.TryGetValue(itemId, out var item) || !ItemPackageContent.IsContainer(item.ItemType))
            return null;
        var rows = item.ItemType == 300
            ? HasFixedDraw(item.UseValue) ? [new ShopReward(300, item.UseValue, 1)] : null
            : packages.Packages.GetValueOrDefault(item.UseValue);
        return rows is { Length: > 0 } && rows.All(r => r.Quantity > 0 &&
            (r.Type == 300 ? HasFixedDraw(r.Value) : IsOrdinaryReward(r))) ? rows : null;
    }

    internal IEnumerable<ShopReward> Resolve(ShopReward reward, int multiplier, Func<int, int> draw)
    {
        var count = checked(reward.Quantity * multiplier);
        if (reward.Type != 300)
        {
            yield return reward with { Quantity = count };
            yield break;
        }
        var pool = packages!.Draws[reward.Value];
        var totalWeight = pool.Sum(candidate => candidate.Weight);
        for (var i = 0; i < count; i++)
        {
            var roll = draw(totalWeight);
            foreach (var choice in pool)
            {
                roll -= choice.Weight;
                if (roll >= 0) continue;
                yield return choice;
                break;
            }
            if (roll >= 0) throw new InvalidDataException("Item reward probabilities do not cover the draw.");
        }
    }

    private bool HasFixedDraw(int pool) => packages?.Draws.TryGetValue(pool, out var choices) == true &&
        choices.All(IsOrdinaryReward);

    internal IReadOnlyList<ShopReward> DrawCandidates(int pool) => packages?.Draws.GetValueOrDefault(pool) ?? [];

    internal ItemDefinition? InventoryContainer(int itemId) => packages is not null &&
        !packages.NonInventoryDraws.ContainsKey(itemId) && definitions.GetValueOrDefault(itemId) is { } item &&
        (item.ItemType == 307 || ItemPackageContent.IsContainer(item.ItemType)) ? item : null;

    internal IReadOnlyList<AccountItem> GrantContainer(Account account, ItemDefinition container, int quantity) =>
        InventoryChanges.Add(account, container.ItemId, container.ItemType, container.MaxStack, quantity);

    internal IReadOnlyList<ShopReward>? PackageRewards(int package) => packages?.Packages.GetValueOrDefault(package);

    private bool IsOrdinaryReward(ShopReward reward) =>
        CurrencyChanges.RewardResource(reward.Type) is not null || reward.Type == 100 &&
        definitions.TryGetValue(reward.Value, out var item) && CanAddOrdinary(item);

    internal IReadOnlyList<AccountItem> GrantFixed(Account account, int type, int value, int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (CurrencyChanges.RewardResource(type) is { } wallet)
        {
            var amount = account.Balances.Single(x => x.Resource == wallet).Amount;
            _ = checked((int)(amount + quantity));
            CurrencyChanges.Add(account, wallet, quantity);
            return [];
        }

        if (type == ShieldProgression.RewardType && value == 0)
        {
            shield.Award(account, quantity);
            return [];
        }

        if (type != 100 || !CanAdd(value))
            throw new InvalidDataException("Unsupported fixed reward.");
        if (definitions[value].MaxStack != 1) return Add(account, value, quantity);
        var rows = new List<AccountItem>();
        for (var i = 0; i < quantity; i++) rows.AddRange(Add(account, value, 1));
        return rows;
    }

    internal IReadOnlyList<AccountItem> Add(Account account, int itemId, int quantity)
    {
        var item = definitions[itemId];
        var (level, option) = item.ItemType switch
        {
            SpecialEquipmentService.InventoryType => (0, special.GenerateOptions(item.ItemId)),
            ArtifactService.ItemType => (0, artifacts.GenerateOptions(item.ItemId)),
            ComicCardService.ItemType => cards.GenerateRewardOptions(item.ItemId),
            var type when Iso8Service.IsIso8(type) => (0, iso8.GenerateRewardOptions(item.ItemId)),
            122 or 602 or Iso8Service.IndividualEnhancementMaterialType or PowerSavingThemeService.ItemType or LobbyThemeService.ItemType => (0, ""),
            PlayerProfileService.NicknameTicketType when PlayerProfileService.IsNicknameTicket(item.ItemId) => (0, ""),
            var type when ItemPackageContent.IsContainer(type) && ContainerRewards(itemId) is not null => (0, ""),
            _ when IsPlainReward(item) || IsUncappedEventToken(item) ||
                   item.ItemType == SpecialIconService.ItemType && iconItems?.Contains(item.ItemId) == true => (0, ""),
            _ => throw new InvalidDataException("No generator for this reward item."),
        };
        var added = InventoryChanges.Add(account, item.ItemId, item.ItemType, IsUncappedEventToken(item) ? 999 : item.MaxStack,
            quantity);
        if (option.Length == 0) return added;
        foreach (var row in added)
        {
            var details = JsonNode.Parse(row.DetailsJson)!.AsObject();
            details["enLv"] = level;
            details["opt"] = option;
            row.DetailsJson = details.ToJsonString();
        }
        return added;
    }
}
