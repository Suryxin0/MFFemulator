using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record UpgradeComicCard(long Serial, IReadOnlyList<long>? Materials) : ComicCardAction;
public sealed record BatchUpgradeComicCards(int Grade) : ComicCardAction;
public sealed record ConvertComicCardQuality(long Serial, long Material) : ComicCardAction;
public sealed record AwakenComicCard(long Serial, IReadOnlyList<long> Materials) : ComicCardAction;
public sealed record RerollComicCard(long Serial, long Material, IReadOnlySet<int> FixedSlots) : ComicCardAction;
public sealed record ReawakenComicCard(long Serial, long Ticket, int Color) : ComicCardAction;

public sealed partial class ComicCardService
{
    private readonly Dictionary<(int Group, int Grade), ComicCardDefinition> variants =
        data.Items.Values.ToDictionary(x => (x.Group, x.Grade));
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;

    private JsonObject? Upgrade(Account account, UpgradeComicCard action)
    {
        if (FindCard(account, action.Serial) is not { } target || Wear(target) ||
            Read(account, "accountInfo") is not JsonObject profile) return null;
        var before = data.Items[target.ItemId];
        if (before.Grade >= data.MaxGrade) return null;
        var price = data.Prices[before.Grade];
        var deck = ReadDeck(account, profile);
        var growth = conversionRules[(before.Grade, false)].ItemId;
        var serials = action.Materials ?? AutomaticGrowth(account, growth)
            .SelectMany(stack => Enumerable.Repeat(stack.InstanceId, (int)Math.Min(stack.Quantity, price.Materials)))
            .Concat(AutomaticCards(account, deck, before.Grade).Where(x => x.InstanceId != target.InstanceId).Select(x => x.InstanceId))
            .Take(price.Materials).ToArray();
        var inputs = Materials(account, deck, target, serials, price.Materials, item =>
            IsGrowth(item, growth) || item.ItemType == ItemType &&
            data.Items.TryGetValue(item.ItemId, out var card) && card.Grade == before.Grade);
        if (inputs is null) return null;

        RetainCollection(account);
        var result = UpgradeCard(target);
        result["lockYN"] = (int?)Fields(target)["lockYN"] ?? 0;
        AddUpgradeReply(account, result, ConsumeRows(account, inputs), price.Upgrade);
        Story.EpicQuestActivities.Record(account, Story.EpicQuestActivity.CardUpgraded, 1);
        DailyAchievementEvents.Record(account, DailyAchievementActivity.CardUpgraded);
        return result;
    }

    private JsonObject? BatchUpgrade(Account account, BatchUpgradeComicCards action)
    {
        if (action.Grade < 1 || action.Grade >= data.MaxGrade ||
            Read(account, "accountInfo") is not JsonObject profile) return null;
        var price = data.Prices[action.Grade];
        var deck = ReadDeck(account, profile);
        var cards = new Queue<AccountItem>(AutomaticCards(account, deck, action.Grade));
        var growth = conversionRules[(action.Grade, false)].ItemId;
        var stacks = AutomaticGrowth(account, growth).ToArray();
        var available = stacks.Sum(x => x.Quantity);
        if (cards.Count == 0 || cards.Count + available <= price.Materials) return null;
        var used = new Dictionary<AccountItem, long>();
        var results = new JsonArray();
        var stackIndex = 0;
        RetainCollection(account);
        while (cards.Count > 0 && cards.Count + available > price.Materials)
        {
            var target = cards.Dequeue();
            var needed = price.Materials;
            // The client counts growth cards first. Use stable inventory ISNs
            // where the server owns the ordering within the same priority.
            while (needed > 0 && available > 0)
            {
                var stack = stacks[stackIndex];
                var previous = used.GetValueOrDefault(stack);
                var take = (int)Math.Min(needed, stack.Quantity - previous);
                used[stack] = previous + take;
                if (used[stack] == stack.Quantity) stackIndex++;
                needed -= take;
                available -= take;
            }
            for (var i = 0; i < needed; i++) used.Add(cards.Dequeue(), 1);
            results.Add(UpgradeCard(target));
        }
        var result = new JsonObject { ["upCard"] = results };
        AddUpgradeReply(account, result, ConsumeRows(account, used), checked(price.Upgrade * results.Count));
        Story.EpicQuestActivities.Record(account, Story.EpicQuestActivity.CardUpgraded, results.Count);
        DailyAchievementEvents.Record(account, DailyAchievementActivity.CardUpgraded, results.Count);
        return result;
    }

    private IEnumerable<AccountItem> AutomaticCards(Account account, Deck deck, int grade) =>
        account.Items.Where(x => x.ItemType == ItemType && x.Quantity == 1 && !deck.Mounted.ContainsKey(x.InstanceId) &&
                !Locked(x) && data.Items.TryGetValue(x.ItemId, out var card) && card.Grade == grade)
            .OrderBy(x => x.InstanceId);

    private IEnumerable<AccountItem> AutomaticGrowth(Account account, int itemId) =>
        account.Items.Where(x => IsGrowth(x, itemId) && x.Quantity > 0 && !Wear(x) && !Locked(x))
            .OrderBy(x => x.InstanceId);

    private JsonObject UpgradeCard(AccountItem item)
    {
        var before = data.Items[item.ItemId];
        var next = variants[(before.Group, before.Grade + 1)];
        var quality = probabilities.DrawQuality(before.Grade, Roll);
        var option = BaseOptions(next, quality);
        item.ItemId = next.Id;
        var fields = Fields(item);
        fields["enLv"] = quality;
        fields["opt"] = option;
        item.DetailsJson = fields.ToJsonString();
        return new() { ["isn"] = item.InstanceId, ["id"] = next.Id, ["quality"] = quality, ["option"] = option };
    }

    private static void AddUpgradeReply(Account account, JsonObject result, JsonArray updates, long gold)
    {
        result["coin"] = CurrencyChanges.Spend(account, "gcoin", gold);
        result["updateItemList"] = updates;
        result["dcec"] = Read(account, "dcInfo")?["dcec"]?.DeepClone() ?? JsonValue.Create(0);
        result["aro"] = Read(account, "aro");
    }

    private Dictionary<AccountItem, long>? Materials(Account account, Deck deck, AccountItem target,
        IReadOnlyList<long> serials, int count, Func<AccountItem, bool> eligible)
    {
        if (serials.Count != count) return null;
        var inputs = new Dictionary<AccountItem, long>();
        foreach (var entries in serials.GroupBy(x => x))
        {
            if (entries.Key == target.InstanceId || deck.Mounted.ContainsKey(entries.Key) ||
                account.Items.SingleOrDefault(x => x.InstanceId == entries.Key) is not { } item ||
                item.Quantity < entries.Count() || Wear(item) || !eligible(item)) return null;
            inputs.Add(item, entries.Count());
        }
        return inputs;
    }

    private bool IsGrowth(AccountItem item, int id) =>
        item.ItemId == id && conversionOutputs.TryGetValue(id, out var definition) && item.ItemType == definition.ItemType;
    private static bool Locked(AccountItem item) => (int?)Fields(item)["lockYN"] == 1;

    private int Roll(int upper)
    {
        var result = draw(upper);
        if (result < 0 || result >= upper) throw new InvalidOperationException("Comic-card RNG returned an invalid draw.");
        return result;
    }

    private string BaseOptions(ComicCardDefinition card, int quality) =>
        string.Join(',', data.Qualities[card.BaseId][quality - 1].Take(Math.Min(card.Grade, data.MaxGrade)).Select(DrawOption));

    internal (int Quality, string Options) GenerateRewardOptions(int itemId)
    {
        var card = data.Items[itemId];
        var quality = probabilities.DrawQuality(Math.Min(card.Grade, data.MaxGrade), Roll);
        return (quality, BaseOptions(card, quality));
    }

    private string DrawOption(int group)
    {
        var roll = Roll(10_000);
        foreach (var row in data.Options[group])
        {
            roll -= row[4];
            if (roll < 0)
            {
                var value = row[2] == row[3] ? row[2] : checked(row[2] + Roll(row[3] - row[2] + 1));
                return ComicCardContent.EncodeOption(group, row, value);
            }
        }
        throw new InvalidDataException("Comic-card option group has no candidate for the draw.");
    }

    private static JsonArray ConsumeRows(Account account, IEnumerable<KeyValuePair<AccountItem, long>> inputs)
    {
        var rows = new JsonArray();
        foreach (var (item, qty) in inputs)
        {
            InventoryChanges.Consume(account, item, qty);
            rows.Add(ItemRow(item));
        }
        return rows;
    }

    private static JsonObject ItemRow(AccountItem item)
    {
        var row = Fields(item);
        row["id"] = item.ItemId;
        row["isn"] = item.InstanceId;
        row["qty"] = item.Quantity;
        row["type"] = item.ItemType;
        return row;
    }
}
