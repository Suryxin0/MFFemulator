using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public abstract record ComicCardAction;
public sealed record OpenComicCardDeck(int Number) : ComicCardAction;
public sealed record EquipComicCard(long Serial, int Deck, int Slot, bool Remove) : ComicCardAction;
public sealed record SaveComicCardContents(IReadOnlyDictionary<int, int> Values) : ComicCardAction;
public sealed record LockComicCard(long Serial, bool Locked) : ComicCardAction;
public sealed record SellComicCards(IReadOnlyDictionary<long, long> Amounts) : ComicCardAction;
public sealed record ConvertComicCards(IReadOnlyList<long> Serials) : ComicCardAction;
public sealed record CompleteComicCardBook(int Group) : ComicCardAction;

public sealed partial class ComicCardService(IHeroGrowthAccountStore accounts, ComicCardContent data, ItemIndexContent index,
    ComicCardProbabilities probabilities, Func<int, int>? random = null, TimedActivityContent? timedActivities = null)
{
    public const int ItemType = 106;
    public const int ReawakenTicketType = 346;
    public const string CollectionField = "CCInfo";
    private const string DeckField = "cardDeck";
    private const string PurchasedField = "numCardDecksPurchased";
    private const int SlotCount = 5;
    private readonly HashSet<int> bookItems = data.Books.Values.SelectMany(x => x.Items).ToHashSet();
    private readonly Dictionary<int, ItemDefinition> conversionOutputs = index.Items
        .Where(x => x.ItemType is 130 or 139).ToDictionary(x => x.ItemId);
    private readonly HashSet<int> premiumGroups = data.Items.Values.Where(x => x.Grade > data.MaxGrade)
        .Select(x => x.Group).ToHashSet();
    private readonly Dictionary<(int Grade, bool Premium), ComicCardConversion> conversionRules =
        data.Conversions.ToDictionary(x => (x.Grade, x.Premium));

    public Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint,
        ComicCardAction action, CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "comicCard:" + operation + ":" +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (await receipts.FindAsync(key, token) is { } previous)
            {
                var replay = JsonNode.Parse(previous.ValueJson)!.AsObject();
                return timedActivities is null ? replay : TimedActivities.RefreshReplay(account, timedActivities, now, replay);
            }
            var desc = action switch
            {
                OpenComicCardDeck x => Open(account, x),
                EquipComicCard x => Equip(account, x),
                SaveComicCardContents x => SaveContents(account, x),
                LockComicCard x => Lock(account, x),
                SellComicCards x => Sell(account, x),
                ConvertComicCards x => ConvertToMaterials(account, x),
                CompleteComicCardBook x => CompleteBook(account, x),
                UpgradeComicCard x => Upgrade(account, x),
                BatchUpgradeComicCards x => BatchUpgrade(account, x),
                ConvertComicCardQuality x => ConvertQuality(account, x),
                AwakenComicCard x => Awaken(account, x),
                RerollComicCard x => Reroll(account, x),
                ReawakenComicCard x => Reawaken(account, x),
                _ => null,
            };
            if (desc is null) return null;
            if (action is not CompleteComicCardBook) desc["ugi"] = CurrencyChanges.Project(account);
            var reply = new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
            if (timedActivities is not null) TimedActivities.ApplyEvents(account, timedActivities, now, reply);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = reply.ToJsonString() });
            return reply;
        }, cancellationToken);

    public static void ProjectDeckDefaults(JsonObject profile)
    {
        if (!profile.ContainsKey(PurchasedField)) profile[PurchasedField] = 0;
        if (!profile.ContainsKey(DeckField))
            profile[DeckField] = new JsonObject { ["1"] = EmptySlots(), ["2"] = EmptySlots() };
    }

    public JsonObject Collection(Account account)
    {
        var value = Read(account, CollectionField)?.AsObject() ?? new JsonObject();
        var saved = Ids(value, "CList");
        var actual = account.Items.Where(x => x.ItemType == ItemType && x.Quantity == 1 && bookItems.Contains(x.ItemId))
            .Select(x => x.ItemId).Distinct().Where(i => !saved.Contains(i.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal));
        var added = actual.Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
        if (added.Length > 0 || !value.ContainsKey("CList")) value["CList"] = string.Join(',', saved.Concat(added));
        if (!value.ContainsKey("CBList")) value["CBList"] = "";
        return value;
    }

    private JsonObject? Open(Account account, OpenComicCardDeck action)
    {
        if (action.Number != 2 || Read(account, "accountInfo") is not JsonObject profile) return null;
        var deck = ReadDeck(account, profile);
        if (deck.Purchased >= 1 || !CurrencyChanges.TrySpendCrystals(account, data.SecondDeckCost)) return null;
        profile[PurchasedField] = 1;
        Save(account, "accountInfo", profile);
        return new() { [DeckField] = deck.Slots.DeepClone(), [PurchasedField] = 1 };
    }

    private JsonObject? Equip(Account account, EquipComicCard action)
    {
        if (action.Deck is not (1 or 2) || action.Slot is < 0 or >= SlotCount ||
            FindCard(account, action.Serial) is not { } card || Read(account, "accountInfo") is not JsonObject profile) return null;
        var deck = ReadDeck(account, profile);
        if (action.Deck > deck.Purchased + 1) return null;
        var slots = deck.Slots[action.Deck.ToString(CultureInfo.InvariantCulture)]!.AsArray();
        var current = (long)slots[action.Slot]!;
        if (action.Remove)
        {
            if (current != action.Serial || (int?)Fields(card)["enLv"] is not { } quality ||
                !data.Prices.TryGetValue(quality, out var price) ||
                !CurrencyChanges.TrySpendCrystals(account, price.Unequip)) return null;
            slots[action.Slot] = 0L;
            SetWear(card, false);
        }
        else
        {
            if (Wear(card)) return null;
            var group = data.Items[card.ItemId].Group;
            // Supported client already selects at most one card of a group
            // per deck. Check the authoritative slots, not old error codes.
            if (slots.Where((_, index) => index != action.Slot).Any(x =>
                    (long)x! != 0 && data.Items[deck.Mounted[(long)x!].ItemId].Group == group)) return null;
            if (current > 0) SetWear(deck.Mounted[current], false);
            SetWear(card, true);
            slots[action.Slot] = action.Serial;
        }
        Save(account, "accountInfo", profile);
        var result = new JsonObject { [DeckField] = deck.Slots.DeepClone(), ["isn"] = action.Serial,
            ["slotNo"] = action.Slot, ["deckNo"] = action.Deck };
        if (!action.Remove) result["lockYN"] = (int?)Fields(card)["lockYN"] ?? 0;
        return result;
    }

    private JsonObject? SaveContents(Account account, SaveComicCardContents action)
    {
        if (Read(account, "accountInfo") is not JsonObject profile || action.Values.Count == 0) return null;
        var unlocked = (int?)profile[PurchasedField] ?? 0;
        if (action.Values.Any(x => !data.Contents.ContainsKey(x.Key) || x.Value < 1 || x.Value > unlocked + 1))
            return null;
        var contents = Read(account, "cardContents")?.AsObject() ?? new JsonObject();
        foreach (var (content, deck) in action.Values) contents[content.ToString(CultureInfo.InvariantCulture)] = deck;
        Save(account, "cardContents", contents);
        return new() { ["cardContents"] = contents };
    }

    private JsonObject? Lock(Account account, LockComicCard action)
    {
        if (FindCard(account, action.Serial) is not { } item) return null;
        var value = Fields(item);
        value["lockYN"] = action.Locked ? 1 : 0;
        item.DetailsJson = value.ToJsonString();
        return new() { ["isn"] = item.InstanceId, ["lockYN"] = action.Locked ? 1 : 0 };
    }

    private JsonObject? Sell(Account account, SellComicCards action)
    {
        if (action.Amounts.Count == 0 || Read(account, "accountInfo") is not JsonObject profile) return null;
        var deck = ReadDeck(account, profile);
        var selected = new List<AccountItem>();
        long proceeds = 0;
        foreach (var (serial, amount) in action.Amounts)
        {
            if (amount != 1 || FindCard(account, serial) is not { } item || deck.Mounted.ContainsKey(serial)) return null;
            var price = data.Items[item.ItemId].Sell;
            if (price <= 0) return null;
            proceeds = checked(proceeds + price);
            selected.Add(item);
        }
        RetainCollection(account);
        var rows = new JsonArray();
        foreach (var card in selected)
        {
            InventoryChanges.Consume(account, card, 1);
            rows.Add(new JsonObject { ["itemISN"] = card.InstanceId, ["itemQty"] = 0 });
        }
        return new() { ["success"] = rows, ["fail"] = new JsonArray(), ["coin"] = CurrencyChanges.Add(account, "gcoin", proceeds) };
    }

    private JsonObject? ConvertToMaterials(Account account, ConvertComicCards action)
    {
        if (action.Serials.Count == 0 || action.Serials.Distinct().Count() != action.Serials.Count ||
            Read(account, "accountInfo") is not JsonObject profile) return null;
        var deck = ReadDeck(account, profile);
        var selected = new List<AccountItem>(action.Serials.Count);
        var totals = new Dictionary<int, int>();
        long cost = 0;
        foreach (var serial in action.Serials)
        {
            if (FindCard(account, serial) is not { } card || deck.Mounted.ContainsKey(serial)) return null;
            var definition = data.Items[card.ItemId];
            if (!conversionRules.TryGetValue((definition.Grade, premiumGroups.Contains(definition.Group)), out var rule))
                return null;
            totals[rule.ItemId] = checked(totals.GetValueOrDefault(rule.ItemId) + rule.Quantity);
            cost = checked(cost + rule.Cost);
            selected.Add(card);
        }

        // The client selects the material ISNs. Keep already earned book
        // ownership, but do not backfill unrelated progress on reads.
        RetainCollection(account);
        var coin = CurrencyChanges.Spend(account, "gcoin", cost);
        foreach (var card in selected) InventoryChanges.Consume(account, card, 1);
        var updates = new JsonArray();
        var rewards = new JsonArray();
        foreach (var (id, qty) in totals)
        {
            var output = conversionOutputs[id];
            foreach (var item in InventoryChanges.Add(account, id, output.ItemType, output.MaxStack, qty))
            {
                updates.Add(ItemRow(item));
            }
            rewards.Add(new JsonObject { ["hl"] = 0, ["orderID"] = 0, ["qty"] = qty, ["id"] = 0, ["type"] = 100, ["value"] = id });
        }
        return new() { ["updateItemList"] = updates, ["attachedItemList"] = rewards, ["coin"] = coin,
            ["aro"] = Read(account, "aro") };
    }

    internal bool CanConsume(Account account, AccountItem card) => Read(account, "accountInfo") is JsonObject profile &&
        FindCard(account, card.InstanceId) is not null && !ReadDeck(account, profile).Mounted.ContainsKey(card.InstanceId);

    internal void RetainCollection(Account account)
    {
        var saved = Read(account, CollectionField);
        var collection = Collection(account);
        if (!JsonNode.DeepEquals(saved, collection) && (Ids(collection, "CList").Length > 0 || saved is not null))
            Save(account, CollectionField, collection);
    }

    private JsonObject? CompleteBook(Account account, CompleteComicCardBook action)
    {
        if (!data.Books.TryGetValue(action.Group, out var book)) return null;
        var collection = Collection(account);
        var owned = Ids(collection, "CList").ToHashSet(StringComparer.Ordinal);
        var completed = Ids(collection, "CBList");
        var group = action.Group.ToString(CultureInfo.InvariantCulture);
        if (completed.Contains(group, StringComparer.Ordinal) ||
            !book.Items.All(i => owned.Contains(i.ToString(CultureInfo.InvariantCulture)))) return null;
        collection["CBList"] = string.Join(',', completed.Append(group));
        Save(account, CollectionField, collection);
        return new() { ["CBList"] = collection["CBList"]!.DeepClone() };
    }

    private Deck ReadDeck(Account account, JsonObject profile)
    {
        ProjectDeckDefaults(profile);
        var purchased = (int?)profile[PurchasedField] ?? throw new InvalidDataException("Card deck ownership is missing.");
        if (purchased is not (0 or 1) || profile[DeckField] is not JsonObject container)
            throw new InvalidDataException("Card deck storage has an unsupported shape.");
        var mounted = new Dictionary<long, AccountItem>();
        for (var i = 1; i <= 2; i++)
        {
            var key = i.ToString(CultureInfo.InvariantCulture);
            if (!container.ContainsKey(key)) container[key] = EmptySlots();
            if (container[key] is not JsonArray { Count: SlotCount } slots)
                throw new InvalidDataException("A card deck does not have five slots.");
            foreach (var value in slots)
            {
                var serial = (long?)value ?? throw new InvalidDataException("A card slot has no serial.");
                if (serial == 0) continue;
                if (i > purchased + 1 || FindCard(account, serial) is not { } card || !Wear(card) || !mounted.TryAdd(serial, card))
                    throw new InvalidDataException("A mounted card does not match its inventory or owned deck.");
            }
        }
        if (account.Items.Any(x => x.ItemType == ItemType && Wear(x) && !mounted.ContainsKey(x.InstanceId)))
            throw new InvalidDataException("Inventory contains a worn card without its deck reference.");
        return new(purchased, container, mounted);
    }

    private static JsonArray EmptySlots() => new(0L, 0L, 0L, 0L, 0L);
    private sealed record Deck(int Purchased, JsonObject Slots, Dictionary<long, AccountItem> Mounted);
    private AccountItem? FindCard(Account account, long serial) => account.Items.SingleOrDefault(x =>
        x.InstanceId == serial && x.ItemType == ItemType && x.Quantity == 1 && data.Items.ContainsKey(x.ItemId));
    private static JsonObject Fields(AccountItem item) => JsonNode.Parse(item.DetailsJson)!.AsObject();
    private static bool Wear(AccountItem item) => (int?)Fields(item)["wear"] == 1;
    private static void SetWear(AccountItem card, bool worn)
    {
        var fields = Fields(card);
        fields["wear"] = worn ? 1 : 0;
        card.DetailsJson = fields.ToJsonString();
    }
    private static string[] Ids(JsonObject fields, string key) =>
        ((string?)fields[key] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
    private static JsonNode? Read(Account account, string field) =>
        account.Progress.SingleOrDefault(x => x.Name == field) is { } row ? JsonNode.Parse(row.ValueJson) : null;
    private static void Save(Account account, string key, JsonNode value)
    {
        var row = account.Progress.SingleOrDefault(x => x.Name == key);
        var json = value.ToJsonString();
        if (row is null) account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = key, ValueJson = json });
        else row.ValueJson = json;
    }
}
