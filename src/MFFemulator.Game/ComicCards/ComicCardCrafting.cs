using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed partial class ComicCardService
{
    private JsonObject? ConvertQuality(Account account, ConvertComicCardQuality action)
    {
        if (FindCard(account, action.Serial) is not { } target || Read(account, "accountInfo") is not JsonObject profile)
            return null;
        var card = data.Items[target.ItemId];
        if (card.Grade < data.MaxGrade) return null;
        var deck = ReadDeck(account, profile);
        var premium = premiumGroups.Contains(card.Group);
        var inputs = Materials(account, deck, target, [action.Material], 1,
            item => IsSixStarMaterial(item, premium));
        if (inputs is null) return null;

        var quality = probabilities.ConvertQuality(data.MaxGrade, Roll);
        var fields = Fields(target);
        var option = BaseOptions(card, quality);
        var rebased = RebaseCraftedOptions(CraftedSlots(fields, "awakenOptionData", card), quality);
        fields["enLv"] = quality;
        fields["opt"] = option;
        if (rebased.Length > 0) fields["awakenOptionData"] = string.Join(',', rebased);
        RetainCollection(account);
        target.DetailsJson = fields.ToJsonString();
        var result = new JsonObject
        {
            ["isn"] = target.InstanceId, ["quality"] = quality, ["option"] = option,
            ["updateItemList"] = ConsumeRows(account, inputs), ["aro"] = Read(account, "aro"),
            ["coin"] = CurrencyChanges.Spend(account, "gcoin", data.Prices[card.Grade].Convert),
        };
        CopyCraftedFields(fields, result);
        return result;
    }

    private JsonObject? Awaken(Account account, AwakenComicCard action)
    {
        if (FindCard(account, action.Serial) is not { } target || Read(account, "accountInfo") is not JsonObject profile)
            return null;
        var card = data.Items[target.ItemId];
        if (!premiumGroups.Contains(card.Group) || card.Grade < data.MaxGrade ||
            !variants.TryGetValue((card.Group, card.Grade + 1), out var next)) return null;
        var deck = ReadDeck(account, profile);
        var price = data.Prices[card.Grade];
        var inputs = Materials(account, deck, target, action.Materials, price.Materials,
            item => IsSixStarMaterial(item, true));
        if (inputs is null || PlanCubes(account, price.Awaken) is not { } cubes) return null;

        var fields = Fields(target);
        var quality = RequiredQuality(fields);
        var options = RebaseCraftedOptions(CraftedSlots(fields, "awakenOptionData", card), quality);
        var colors = CraftedSlots(fields, "awakenColor", card);
        var nextSlot = options.Length + 1;
        fields["awakenOptionData"] = string.Join(',', options.Append(DrawOption(data.Awaken[100 * nextSlot + quality].Options)));
        fields["awakenColor"] = string.Join(',', colors.Append(DrawColor()));
        RetainCollection(account);
        target.ItemId = next.Id;
        target.DetailsJson = fields.ToJsonString();
        var result = CraftedReply(target, fields);
        result["updateItemList"] = ConsumeRows(account, cubes.Concat(inputs));
        result["aro"] = Read(account, "aro");
        return result;
    }

    private JsonObject? Reroll(Account account, RerollComicCard action)
    {
        if (FindCard(account, action.Serial) is not { } target || Read(account, "accountInfo") is not JsonObject profile)
            return null;
        var card = data.Items[target.ItemId];
        var slotCount = card.Grade - data.MaxGrade;
        if (slotCount <= 0 || !premiumGroups.Contains(card.Group) ||
            action.FixedSlots.Any(x => x < 1 || x > slotCount) || action.FixedSlots.Count >= slotCount) return null;
        var deck = ReadDeck(account, profile);
        var premiumGrowth = conversionRules[(data.MaxGrade, true)].ItemId;
        var inputs = Materials(account, deck, target, [action.Material], 1, item => IsGrowth(item, premiumGrowth) ||
            item.ItemType == ItemType && data.Items.TryGetValue(item.ItemId, out var material) &&
            material.Grade >= data.MaxGrade && premiumGroups.Contains(material.Group));
        var price = data.Prices[card.Grade];
        if (inputs is null || PlanCubes(account, price.RerollCubes) is not { } cubes) return null;

        var fields = Fields(target);
        var quality = RequiredQuality(fields);
        var options = RebaseCraftedOptions(CraftedSlots(fields, "awakenOptionData", card), quality);
        var colors = CraftedSlots(fields, "awakenColor", card);
        if (action.FixedSlots.Count > 0 && !CurrencyChanges.TrySpendCrystals(account, data.OptionLock[action.FixedSlots.Count]))
            return null;
        for (var slot = 1; slot <= options.Length; slot++)
        {
            if (action.FixedSlots.Contains(slot)) continue;
            colors[slot - 1] = DrawColor();
            options[slot - 1] = DrawOption(data.Awaken[100 * slot + quality].Options);
        }
        fields["awakenOptionData"] = string.Join(',', options);
        fields["awakenColor"] = string.Join(',', colors);
        RetainCollection(account);
        target.DetailsJson = fields.ToJsonString();

        var result = CraftedReply(target, fields);
        var materialItem = inputs.Keys.Single();
        var gold = CurrencyChanges.Spend(account, "gcoin", action.FixedSlots.Count == 0 ? price.RerollGold : 0);
        var cubeRows = ConsumeRows(account, cubes);
        InventoryChanges.Consume(account, materialItem, 1);
        result["item"] = QuantityRow(cubes.Keys.First());
        result["mISN"] = materialItem.ItemType == ItemType ? new JsonArray(JsonValue.Create(materialItem.InstanceId)) : new JsonArray();
        var updates = new JsonArray();
        if (materialItem.ItemType != ItemType) updates.Add(QuantityRow(materialItem));
        foreach (var row in cubeRows.Skip(1)) updates.Add(row!.DeepClone());
        if (updates.Count > 0) result["updateItemList"] = updates;
        result["coin"] = gold;
        result["crystal"] = gold; // Legacy scalar mirrors gold; ugi contains the crystal balance.
        result["aro"] = Read(account, "aro");
        return result;
    }

    private JsonObject? Reawaken(Account account, ReawakenComicCard action)
    {
        if (FindCard(account, action.Serial) is not { } target || Read(account, "accountInfo") is not JsonObject profile ||
            action.Color is < 1 or > 3 || account.Items.SingleOrDefault(x => x.InstanceId == action.Ticket &&
                x.ItemType == ReawakenTicketType && x.Quantity > 0) is not { } ticket ||
            !data.ReawakenTickets.TryGetValue(ticket.ItemId, out var affected))
            return null;
        var card = data.Items[target.ItemId];
        if (card.Grade - data.MaxGrade < affected || !premiumGroups.Contains(card.Group)) return null;
        ReadDeck(account, profile);

        var fields = Fields(target);
        var quality = RequiredQuality(fields);
        var colors = CraftedSlots(fields, "awakenColor", card);
        Array.Fill(colors, action.Color.ToString(CultureInfo.InvariantCulture), 0, affected);
        // The confirmation resets the existing crafted abilities and colors
        // the slots specified by the ticket. Quality and base options survive.
        fields["awakenOptionData"] = string.Join(',', Enumerable.Range(1, colors.Length)
            .Select(slot => DrawOption(data.Awaken[100 * slot + quality].Options)));
        fields["awakenColor"] = string.Join(',', colors);
        target.DetailsJson = fields.ToJsonString();
        InventoryChanges.Consume(account, ticket, 1);
        var result = new JsonObject
        {
            ["isn"] = target.InstanceId, ["quality"] = quality, ["updateItemList"] = new JsonArray(ItemRow(ticket)),
        };
        CopyCraftedFields(fields, result);
        return result;
    }

    private bool IsSixStarMaterial(AccountItem item, bool allowPremiumGrowth) =>
        IsGrowth(item, conversionRules[(data.MaxGrade, false)].ItemId) ||
        allowPremiumGrowth && IsGrowth(item, conversionRules[(data.MaxGrade, true)].ItemId) ||
        item.ItemType == ItemType && data.Items.TryGetValue(item.ItemId, out var card) && card.Grade >= data.MaxGrade;

    private Dictionary<AccountItem, long>? PlanCubes(Account account, int cost)
    {
        var result = new Dictionary<AccountItem, long>();
        long remaining = cost;
        foreach (var item in account.Items.Where(x => x.ItemId == data.CoreItem && x.ItemType == 127 && x.Quantity > 0)
                     .OrderBy(x => x.InstanceId))
        {
            var take = Math.Min(remaining, item.Quantity);
            result.Add(item, take);
            remaining -= take;
            if (remaining == 0) return result;
        }
        return null;
    }

    private int RequiredQuality(JsonObject fields) =>
        (int?)fields["enLv"] is int quality && quality >= 1 && quality <= data.MaxQuality ? quality
            : throw new InvalidDataException("Stored comic-card quality is missing or out of range.");

    private string[] CraftedSlots(JsonObject fields, string name, ComicCardDefinition card)
    {
        var slots = Ids(fields, name);
        if (slots.Length != card.Grade - data.MaxGrade)
            throw new InvalidDataException("Stored comic-card crafting slots do not match the card grade.");
        return slots;
    }

    private string[] RebaseCraftedOptions(string[] options, int quality)
    {
        var result = new string[options.Length];
        for (var i = 0; i < options.Length; i++)
        {
            var encoded = options[i];
            var end = encoded.IndexOf('-');
            if (end < 1 || !int.TryParse(encoded.AsSpan(0, end), NumberStyles.None, CultureInfo.InvariantCulture, out var oldGroup) ||
                !data.Options.TryGetValue(oldGroup, out var candidates))
                throw new InvalidDataException("Stored comic-card option has no static group.");
            var previous = candidates.SingleOrDefault(x => ComicCardContent.EncodeOption(oldGroup, x, x[2]) == encoded)
                ?? throw new InvalidDataException("Stored comic-card option has no static candidate.");
            var group = data.Awaken[(i + 1) * 100 + quality].Options;
            var option = data.Options[group].Single(x => x[0] == previous[0] && x[1] == previous[1]);
            result[i] = ComicCardContent.EncodeOption(group, option, option[2]);
        }
        return result;
    }

    private string DrawColor() => probabilities.AwakenColor(Roll).ToString(CultureInfo.InvariantCulture);

    private static JsonObject CraftedReply(AccountItem target, JsonObject fields)
    {
        var result = new JsonObject { ["isn"] = target.InstanceId, ["id"] = target.ItemId, ["lockYN"] = (int?)fields["lockYN"] ?? 0 };
        CopyCraftedFields(fields, result);
        return result;
    }

    private static void CopyCraftedFields(JsonObject fields, JsonObject result)
    {
        foreach (var key in new[] { "awakenOptionData", "awakenColor" })
            if (fields.TryGetPropertyValue(key, out var value)) result[key] = value?.DeepClone();
    }

    private static JsonObject QuantityRow(AccountItem item) => new() { ["isn"] = item.InstanceId, ["qty"] = item.Quantity };
}
