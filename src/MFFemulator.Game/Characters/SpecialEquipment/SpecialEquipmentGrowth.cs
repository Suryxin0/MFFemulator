using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed partial class SpecialEquipmentService
{
    private int Roll(int upper)
    {
        var result = draw(upper);
        if (result < 0 || result >= upper) throw new InvalidOperationException("Special equipment RNG returned an invalid result.");
        return result;
    }

    private string GenerateOption(int group, bool withCount)
    {
        var pick = Roll(SpecialEquipmentContent.OptionScale);
        foreach (var row in data.Options[group])
        {
            pick -= row.Weight;
            if (pick >= 0) continue;
            var value = row.Ability == 99999 ? row.Skill : checked(row.Min + Roll(row.Max - row.Min + 1));
            return FormattableString.Invariant($"{group}-{row.Ability}-{value}") + (withCount ? "-1" : "");
        }
        throw new InvalidDataException("Special equipment option weights did not select a candidate.");
    }

    public string GenerateOptions(int id) => string.Join(',', data.Items[id].Options
        .Where(x => x.Type == 1 && x.GroupId > 0).Select(x => GenerateOption(x.GroupId, true)));

    private string? PreserveFirstOption(string? previous, SpecialGearTemplate destination)
    {
        var first = previous?.Split(',')[0];
        if (string.IsNullOrEmpty(first)) return null;
        return string.Join(',', new[] { first }.Concat(destination.Options.Reverse()
            .Where(x => x.Type == 0 && x.GroupId > 0).Select(x => GenerateOption(x.GroupId, false))));
    }

    private AccountItem? FindOrdinaryMaterial(Account account, long serial, long quantity, out SpecialGearMix? rule)
    {
        rule = null;
        var material = account.Items.SingleOrDefault(x => x.InstanceId == serial);
        if (material is null || quantity <= 0 || material.Quantity < quantity || !NotWorn(material)) return null;
        if (material.ItemType == 9 && data.Materials.TryGetValue(material.ItemId, out var grade))
            rule = data.Mix(9, grade);
        else if (material.ItemType == InventoryType && material.Quantity == 1 &&
            data.Items.TryGetValue(material.ItemId, out var item) && item.Group == data.OrdinaryGroup)
            rule = data.Mix(InventoryType, item.Grade);
        return rule is null ? null : material;
    }

    private JsonObject? Enhance(Account account, EnhanceSpecialGear action)
    {
        if (FindTarget(account, action.Target) is not { } target || target.Template.Group != data.OrdinaryGroup ||
            target.Template.Grade >= data.MaxOrdinaryGrade ||
            action.Materials.Count == 0 || action.Materials.ContainsKey(action.Target.Serial)) return null;
        long points = 0, cost = 0;
        var inputs = new List<(AccountItem Item, long Qty)>();
        foreach (var (serial, qty) in action.Materials)
        {
            if (FindOrdinaryMaterial(account, serial, qty, out var rule) is not { } material) return null;
            points = checked(points + rule!.MaterialPoint * qty);
            cost = checked(cost + rule.EnhanceCoin * qty);
            inputs.Add((material, qty));
        }

        var template = target.Template;
        var progress = (int?)target.Value[target.ProgressKey] ?? 0;
        if (progress < 0) return null;
        points = checked(points + progress);
        var promotions = new List<SpecialGearTemplate>();
        // SimulateEnhance reads the next grade's threshold and carries the
        // remainder forward. The lowest raw grade looks up the grade-2 row.
        while (template.Grade < data.MaxOrdinaryGrade)
        {
            if (data.Mix(InventoryType, Math.Max(2, template.Grade + 1)) is not { MaxPoint: > 0 } rule)
                throw new InvalidDataException("Missing ordinary special equipment enhancement threshold.");
            if (points < rule.MaxPoint) break;
            var next = data.Items.Values.Where(x => x.Group == template.Group && x.Grade == template.Grade + 1).ToArray();
            if (next.Length != 1) return null;
            points -= rule.MaxPoint;
            template = next[0];
            promotions.Add(template);
        }
        var remaining = template.Grade == data.MaxOrdinaryGrade ? 0 : (int)points;
        var options = (string?)target.Value["opt"];
        foreach (var grade in promotions)
            if ((options = PreserveFirstOption(options, grade)) is null) return null;
        var updates = new JsonArray();
        foreach (var (item, qty) in inputs)
        {
            InventoryChanges.Consume(account, item, qty);
            updates.Add(Item(item));
        }
        var coin = CurrencyChanges.Spend(account, "gcoin", cost);
        Story.EpicQuestActivities.Record(account, Story.EpicQuestActivity.SpecialGearEnhanced, 1);
        DailyAchievementEvents.Record(account, DailyAchievementActivity.SpecialGearEnhanced);
        target.Value[target.ProgressKey] = remaining;
        if (promotions.Count > 0) target.Value["opt"] = options;
        return new() { [target.ReplyKey] = target.Apply(template.Id), ["updateItemList"] = updates,
            ["rt"] = promotions.Count == 0 ? 0 : 1, ["dseec"] = 0, ["coin"] = coin };
    }

    private JsonObject? Reroll(Account account, RerollSpecialGear action)
    {
        if (FindTarget(account, action.Target) is not { } target || action.Material == action.Target.Serial ||
            data.Mix(InventoryType, target.Template.Grade) is not {RerollType: InventoryType, RerollQty: 1} rule) return null;
        AccountItem? material;
        if (rule.Premium)
        {
            material = FindGear(account, action.Material);
            if (material is null || !IsCtp(data.Items[material.ItemId])) return null;
        }
        else
        {
            material = FindOrdinaryMaterial(account, action.Material, 1, out var grade);
            if (material is null || grade?.Grade != 6) return null;
        }
        var options = IsCtp(target.Template) ? GenerateOptions(target.Template.Id) :
            PreserveFirstOption((string?)target.Value["opt"], target.Template);
        if (string.IsNullOrEmpty(options)) return null;
        var coin = CurrencyChanges.Spend(account, "gcoin", rule.RerollCoin);
        InventoryChanges.Consume(account, material, 1);
        target.Value["opt"] = options;
        return new() { [target.ReplyKey] = target.Apply(target.Template.Id),
            ["updateItemList"] = new JsonArray(Item(material)), ["coin"] = coin };
    }

    private bool IsCtp(SpecialGearTemplate template) => template.Group != data.OrdinaryGroup && template.Grade >= 6;

    private JsonObject? Awaken(Account account, AwakenSpecialGear action)
    {
        if (FindTarget(account, action.Target) is not { } target || !IsCtp(target.Template) ||
            target.Template.Grade != (action.Repeat ? 7 : 6) ||
            !data.Awaken.TryGetValue(action.Materials.Count, out var rule) ||
            action.Materials.Distinct().Count() != action.Materials.Count || action.Materials.Contains(action.Target.Serial))
            return null;
        var materials = action.Materials.Select(m => FindGear(account, m)).ToArray();
        if (materials.Any(x => x is null || !IsCtp(data.Items[x.ItemId])) ||
            data.Items[materials[0]!.ItemId].Group != target.Template.Group) return null;
        var cost = action.Repeat ? rule.Repeat : rule.First;
        var cores = account.Items.Where(x => x.ItemId == data.CoreItem && x.ItemType == 126 && x.Quantity > 0)
            .OrderBy(x => x.InstanceId).ToArray();
        if (cores.Sum(x => x.Quantity) < cost) return null;

        var confirmation = (int?)SavedConfirmation(account) ?? 0;
        var great = confirmation >= data.ConfirmationMax || (rule.Chance > 0 && Roll(SpecialEquipmentContent.OptionScale) < rule.Chance);
        var grade = great ? 8 : 7;
        var destination = data.Items.Values.SingleOrDefault(x => x.Group == target.Template.Group && x.Grade == grade);
        if (destination is null) return null;
        var options = great ? GenerateOptions(destination.Id) : RefinedOptions(target, destination);
        if (string.IsNullOrEmpty(options)) return null;
        var updated = checked(confirmation + materials.Length - 1);
        if (great) updated = Math.Max(0, updated - data.ConfirmationMax);

        foreach (var item in materials) InventoryChanges.Consume(account, item!, 1);
        var coreUpdates = new JsonArray();
        foreach (var core in cores)
        {
            var qty = Math.Min(core.Quantity, cost);
            InventoryChanges.Consume(account, core, qty);
            coreUpdates.Add(Item(core));
            cost -= (int)qty;
            if (cost == 0) break;
        }
        target.Value["opt"] = options;
        SaveProgress(account, ConfirmationField, JsonValue.Create(updated)!);
        return new() { [target.ReplyKey] = target.Apply(destination.Id), ["rt"] = great ? 2 : 1,
            ["updateItemList"] = coreUpdates, ["mISN"] = new JsonArray(action.Materials.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
            [ConfirmationField] = updated, [ConfirmationConfigField] = data.ConfirmationMax };
    }

    private string? RefinedOptions(Target target, SpecialGearTemplate destination)
    {
        var old = ((string?)target.Value["opt"])?.Split(',');
        var source = target.Template.Options.Where(x => x.Type == 1 && x.GroupId > 0).ToArray();
        var result = destination.Options.Where(x => x.Type == 1 && x.GroupId > 0).ToArray();
        if (old?.Length != source.Length || source.Length < 3 || result.Length != 4) return null;
        var options = new List<string>(4);
        for (var i = 0; i < 3; i++)
        {
            var tokens = old[i].Split('-');
            if (tokens.Length < 4 || !int.TryParse(tokens[0], out var group) || group != source[i].GroupId ||
                !int.TryParse(tokens[1], out var ability) || !int.TryParse(tokens[2], out var value)) return null;
            var groupId = result[i].GroupId;
            if (ability == 99999) value = checked(groupId + value - group);
            if (!data.Options[groupId].Any(x => x.Ability == ability &&
                (ability == 99999 ? x.Skill == value : x.Min <= value && value <= x.Max))) return null;
            tokens[0] = groupId.ToString(CultureInfo.InvariantCulture);
            tokens[2] = value.ToString(CultureInfo.InvariantCulture);
            options.Add(string.Join('-', tokens));
        }
        options.Add(GenerateOption(result[3].GroupId, true));
        return string.Join(',', options);
    }

    private JsonObject? Exchange(Account account, ExchangeSpecialGear action)
    {
        var ticketGrade = action.TicketType - 341;
        // SelectCTPConvertPopup lists C.T.P.s of the ticket's exact grade.
        // Its inventory and equipped entry points use the source's grade.
        if (FindTarget(account, action.Target) is not { } target || !IsCtp(target.Template) ||
            target.Template.Grade != ticketGrade ||
            !data.Items.TryGetValue(action.Result, out var destination) || !IsCtp(destination) ||
            destination.Grade != ticketGrade || data.TicketExcluded.Contains(destination.Id) ||
            account.Items.SingleOrDefault(x => x.InstanceId == action.Ticket && x.Quantity > 0) is not { } ticket ||
            ticket.ItemType != action.TicketType || data.Tickets.GetValueOrDefault(ticket.ItemId) != action.TicketType)
            return null;
        var options = GenerateOptions(destination.Id);
        if (string.IsNullOrEmpty(options)) return null;
        InventoryChanges.Consume(account, ticket, 1);
        target.Value["opt"] = options;
        target.Value["enLv"] = 0;
        target.Value[target.ProgressKey] = 0;
        if (target.Bag is { } oldItem)
        {
            // The client applies inventory deltas by ISN. On an existing C.T.P.
            // it updates the options but keeps the original template and icon.
            InventoryChanges.Consume(account, oldItem, 1);
            var replacement = InventoryChanges.Add(account, destination.Id, InventoryType, 1, 1).Single();
            replacement.DetailsJson = target.Value.ToJsonString();
            var newItem = Item(replacement);
            return new() { ["convertedCTPItem"] = newItem.DeepClone(),
                ["updateItemList"] = new JsonArray(Item(ticket), Item(oldItem), newItem) };
        }

        var updates = new JsonArray(Item(ticket));
        var result = target.Apply(destination.Id);
        return new() { ["convertedCTPItem"] = new JsonObject { ["id"] = destination.Id, ["isn"] = 1,
                ["qty"] = 1, ["type"] = InventoryType, ["opt"] = options, ["wear"] = 0,
                ["lockYN"] = 0, ["enLv"] = 0, ["enPt"] = 0 },
            ["updateItemList"] = updates, ["hero"] = target.Hero!.Project(), ["equip"] = result };
    }
}
