using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public abstract record SwordAction;
public sealed record EnchantSword(long Serial, long Rune) : SwordAction;
public sealed record BatchEnchantSwords(int Level, int Count, long Rune, int[] Purity, bool AutoDisassemble) : SwordAction;
public sealed record UndoSword(long Serial, long Ticket) : SwordAction;
public sealed record ConvertSword(long Serial) : SwordAction;
public sealed record BatchConvertSwords(int Count) : SwordAction;
public sealed record RerollSword(long Serial, long Material, IReadOnlySet<int> LockedSlots) : SwordAction;
public sealed record MountSword(long Serial, int Slot, bool Remove) : SwordAction;
public sealed record DisassembleSwords(IReadOnlyList<long> Serials) : SwordAction;
public sealed record LockSword(long Serial, bool Locked) : SwordAction;
public sealed record SellSwords(IReadOnlyDictionary<long, long> Quantities) : SwordAction;
public sealed record ConvertSwordMaterials(IReadOnlyList<long> Serials) : SwordAction;

public sealed partial class SwordService(IHeroGrowthAccountStore accounts, SwordContent data, ItemIndexContent inventory,
    Func<int, int>? random = null)
{
    public const int BlankType = 10;
    public const int ItemType = 11;
    public const int GrowthType = 12;
    public const int RuneType = 134;
    private const string DeckField = "swordDeck";
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private readonly Dictionary<int, ItemDefinition> items = inventory.Items.ToDictionary(x => x.ItemId);

    public bool SupportsPick(int pickId) => data.Picks.ContainsKey(pickId);

    public IReadOnlyList<AccountItem> GrantPick(Account account, int pickId, int quantity)
    {
        var pick = data.Picks[pickId];
        var itemId = pick.Level == data.MaxLevel ? data.Forms[pick.Element] : data.SwordId;
        var granted = Add(account, itemId, quantity);
        foreach (var row in granted)
        {
            var details = Fields(row);
            details["enLv"] = pick.Level;
            details["opt"] = string.Join(',', Enumerable.Range(1, pick.Level)
                .Select(slot => data.RollOption(pick.Element, slot, draw)));
            details["seuCnt"] = 0;
            row.DetailsJson = details.ToJsonString();
        }
        return granted;
    }

    public Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint, SwordAction action,
        CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "sword:" + operation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var desc = action switch
            {
                EnchantSword x => Enchant(account, x),
                BatchEnchantSwords x => BatchEnchant(account, x),
                UndoSword x => Undo(account, x),
                ConvertSword x => ConvertForm(account, x),
                BatchConvertSwords x => BatchConvert(account, x),
                RerollSword x => Reroll(account, x),
                MountSword x => Mount(account, x),
                DisassembleSwords x => Disassemble(account, x),
                LockSword x => Lock(account, x),
                SellSwords x => Sell(account, x),
                ConvertSwordMaterials x => ConvertMaterials(account, x),
                _ => null,
            };
            if (desc is null) return null;
            desc["ugi"] = CurrencyChanges.Project(account);
            var reply = new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = reply.ToJsonString() });
            return reply;
        }, cancellationToken);

    public void ProjectDeckDefaults(JsonObject profile)
    {
        if (!profile.ContainsKey(DeckField))
            profile[DeckField] = new JsonObject { ["1"] = EmptySlots() };
    }

    private JsonObject? Mount(Account account, MountSword action)
    {
        if (action.Slot < 0 || action.Slot >= data.OptionGroups.Count ||
            Find(account, action.Serial) is not { ItemType: ItemType } sword) return null;
        var (saved, profile, deck) = ReadDeck(account);
        var slots = deck["1"]!.AsArray();
        var previous = (long)slots[action.Slot]!;
        var details = Fields(sword);
        if (action.Remove)
        {
            if (previous != action.Serial || !data.Enchant.TryGetValue(Level(sword), out var rule) ||
                !CurrencyChanges.TrySpendCrystals(account, rule.RemovePrice)) return null;
            slots[action.Slot] = 0L;
            details["wear"] = 0;
        }
        else
        {
            if (Worn(sword) || !data.Enchant.ContainsKey(Level(sword))) return null;
            // The client destroys the old sword in the selected slot on replacement.
            if (previous != 0) InventoryChanges.Consume(account, Find(account, previous)!, 1);
            slots[action.Slot] = action.Serial;
            details["wear"] = 1;
        }
        sword.DetailsJson = details.ToJsonString();
        saved.ValueJson = profile.ToJsonString();
        var response = action.Remove ? new JsonObject { ["isn"] = action.Serial } : InventoryChanges.ProjectItem(sword);
        response[DeckField] = deck.DeepClone();
        response["slotNo"] = action.Slot;
        return response;
    }

    private (AccountProgress Saved, JsonObject Profile, JsonObject Deck) ReadDeck(Account account)
    {
        var saved = account.Progress.Single(x => x.Name == "accountInfo");
        var profile = JsonNode.Parse(saved.ValueJson)!.AsObject();
        ProjectDeckDefaults(profile);
        if (profile[DeckField] is not JsonObject deck ||
            deck["1"] is not JsonArray active || active.Count != data.OptionGroups.Count)
            throw new InvalidDataException("Stored sword deck is missing its active slots.");
        var mounted = new HashSet<long>();
        foreach (var slot in deck.Select(x => x.Value).OfType<JsonArray>().SelectMany(x => x))
        {
            var serial = (long?)slot ?? throw new InvalidDataException("Stored sword slot has no serial.");
            if (serial == 0) continue;
            if (Find(account, serial) is not { ItemType: ItemType } sword || !Worn(sword) || !mounted.Add(serial))
                throw new InvalidDataException("Stored sword slot and inventory instance disagree.");
        }
        if (account.Items.Any(x => x.ItemType == ItemType && Worn(x) && !mounted.Contains(x.InstanceId)))
            throw new InvalidDataException("Stored worn sword has no deck reference.");
        return (saved, profile, deck);
    }

    private JsonArray EmptySlots() => new(Enumerable.Repeat(0L, data.OptionGroups.Count)
        .Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());

    private AccountItem? Find(Account account, long serial) => account.Items.SingleOrDefault(x => x.InstanceId == serial
        && (x.ItemType == BlankType && x.ItemId == data.BlankId && x.Quantity > 0 ||
            x.ItemType == ItemType && x.Quantity == 1 && data.SellPrices.ContainsKey(x.ItemId) && x.ItemId != data.BlankId));

    private AccountItem? FindGrowthMaterial(Account account, long serial) => account.Items.SingleOrDefault(x =>
        x.InstanceId == serial && x.ItemType == GrowthType && x.ItemId == data.Conversion.ResultItemId && x.Quantity > 0);

    private static JsonObject Fields(AccountItem item) => JsonNode.Parse(item.DetailsJson)!.AsObject();
    private static bool Worn(AccountItem item) => (int?)Fields(item)["wear"] == 1;
    private static bool Locked(AccountItem item) => (int?)Fields(item)["lockYN"] == 1;
    private static int Level(AccountItem item) => (int?)Fields(item)["enLv"] ?? 0;
    private static string[] Options(AccountItem item) =>
        ((string?)Fields(item)["opt"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
    private static int UndoCount(AccountItem item) => (int?)Fields(item)["seuCnt"] ?? 0;

    private IReadOnlyList<AccountItem> Add(Account account, int id, int qty)
    {
        var item = items[id];
        return InventoryChanges.Add(account, id, item.ItemType, item.MaxStack, qty);
    }

    private static JsonArray Rows(IEnumerable<AccountItem> items) =>
        new(items.Select(x => (JsonNode?)InventoryChanges.ProjectItem(x)).ToArray());
}
