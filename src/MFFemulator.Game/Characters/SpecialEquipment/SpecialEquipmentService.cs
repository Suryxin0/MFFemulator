using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed partial class SpecialEquipmentService(IHeroGrowthAccountStore accounts, SpecialEquipmentContent data,
    ItemIndexContent index, Func<int, int>? random = null)
{
    public const int InventoryType = 7;
    public const int SecondarySlot = 17;
    public const string ConfirmationField = "ctpAwakenConfirmationPoint";
    public const string ConfirmationConfigField = "ctpAwakenConfigValue";
    private readonly Dictionary<int, ItemDefinition> definitions = index.Items.ToDictionary(x => x.ItemId);
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;

    public static bool IsSlot(int slot) => slot is InventoryType or SecondarySlot;
    public static bool IsTicket(int type) => type is 347 or 348 or 349;
    public static JsonNode? SavedConfirmation(Account account) => ReadProgress(account, ConfirmationField);

    // AccountAdministration scopes receipts to the bound account and generation.
    // Request identity is built by the version adapter; never use cKey alone.
    public Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint,
        SpecialEquipmentAction action, CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "specialEquipment:" + operation + ":" +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var desc = action switch
            {
                EquipSpecialGear x => Equip(account, x),
                UnequipSpecialGear x => Unequip(account, x),
                OpenSpecialGearSlot x => Open(account, x),
                SaveSpecialGearContents x => SaveContents(account, x),
                LockSpecialGear x => Lock(account, x),
                SellSpecialGear x => Sell(account, x),
                ConvertSpecialGear x => ConvertItems(account, x),
                EnhanceSpecialGear x => Enhance(account, x),
                RerollSpecialGear x => Reroll(account, x),
                AwakenSpecialGear x => Awaken(account, x),
                ExchangeSpecialGear x => Exchange(account, x),
                _ => null,
            };
            if (desc is null) return null;
            desc["ugi"] = CurrencyChanges.Project(account);
            var response = new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    private AccountItem? FindGear(Account account, long serial) =>
        account.Items.SingleOrDefault(x => x.InstanceId == serial && x.ItemType == InventoryType &&
            x.Quantity == 1 && data.Items.ContainsKey(x.ItemId) && NotWorn(x));

    private static bool NotWorn(AccountItem item) => (int?)JsonNode.Parse(item.DetailsJson)?["wear"] is null or 0;
    private static JsonObject Fields(AccountItem item) => JsonNode.Parse(item.DetailsJson)!.AsObject();
    private static JsonObject Item(AccountItem item)
    {
        var value = Fields(item);
        value["id"] = item.ItemId;
        value["type"] = item.ItemType;
        value["isn"] = item.InstanceId;
        value["qty"] = item.Quantity;
        return value;
    }

    private static JsonNode? ReadProgress(Account account, string name) =>
        account.Progress.SingleOrDefault(x => x.Name == name) is { } fragment ? JsonNode.Parse(fragment.ValueJson) : null;

    private static void SaveProgress(Account account, string name, JsonNode value)
    {
        var row = account.Progress.SingleOrDefault(x => x.Name == name);
        if (row is null)
        {
            row = new AccountProgress { AccountId = account.Id, Name = name, ValueJson = "null" };
            account.Progress.Add(row);
        }
        row.ValueJson = value.ToJsonString();
    }

    private static Hero? FindHero(Account account, int group)
    {
        if (group <= 0) return null;
        return account.Characters.Select(c => new Hero(c, JsonNode.Parse(c.DetailsJson)!.AsObject(), group))
            .SingleOrDefault(c => (int?)c.Value["gid"] == group && c.Value["equipments"] is JsonArray);
    }

    private sealed record Hero(AccountCharacter Row, JsonObject Value, int Group)
    {
        public JsonArray Equipments => Value["equipments"]!.AsArray();
        public JsonObject? Slot(int slot)
        {
            var result = Equipments.OfType<JsonObject>().SingleOrDefault(x => (int?)x["type"] == slot);
            if (result is not null && (int?)result["gid"] != Group)
                throw new InvalidDataException("Saved special equipment slot does not match its hero.");
            return result;
        }
        public void Save() => Row.DetailsJson = Value.ToJsonString();
        public JsonObject Project()
        {
            var copy = Value.DeepClone().AsObject();
            copy["id"] = Row.CharacterId;
            copy["lv"] = Row.Level;
            copy["exp"] = Row.Experience;
            return copy;
        }
    }

    private sealed record Target(AccountItem? Bag, Hero? Hero, JsonObject Value, SpecialGearTemplate Template)
    {
        public string ReplyKey => Bag is null ? "equip" : "item";
        public string ProgressKey => Bag is null ? "ep" : "enPt";
        public JsonObject Apply(int itemId)
        {
            if (Bag is not null)
            {
                Bag.ItemId = itemId;
                Bag.DetailsJson = Value.ToJsonString();
                return Item(Bag);
            }
            Value["id"] = itemId;
            Hero!.Save();
            return Value.DeepClone().AsObject();
        }
    }

    private Target? FindTarget(Account account, SpecialGearTarget target)
    {
        if (target is { Serial: > 0, Hero: 0, Slot: 0 } && FindGear(account, target.Serial) is { } item)
            return new(item, null, Fields(item), data.Items[item.ItemId]);
        if (target.Serial != 0 || !IsSlot(target.Slot) || FindHero(account, target.Hero) is not { } hero ||
            hero.Slot(target.Slot) is not { } value || !data.Items.TryGetValue((int?)value["id"] ?? 0, out var template)) return null;
        return new(null, hero, value, template);
    }
}
