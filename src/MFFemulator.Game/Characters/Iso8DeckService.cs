using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

// Deck ownership lives in hero details; the inventory keeps the same ISN when worn.
// The existing account transaction commits both together with the receipt.
public sealed partial class Iso8Service(IHeroGrowthAccountStore accounts, Iso8Content content, Func<int, int>? random = null)
{
    private readonly Func<int, int> draw = random ?? (max => RandomNumberGenerator.GetInt32(max));
    private const string EmptySlots = "0,0,0,0,0,0,0,0";

    public static bool IsIso8(int itemType) => itemType is >= 200 and <= 207;

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> p, CancellationToken cancellationToken = default) =>
        ExecuteAsync(session, operation, p, account => operation switch
            {
                "EnchantISO8" => Enchant(account, p),
                "CombineISO8" or "CombineISO8Multi" => Combine(account, operation, p),
                "AwakenISO8" or "AwakenDirectISO8" => Awaken(account, operation, p),
                "ChangeOptionISO8" => ChangeOption(account, p),
                _ => ChangeDeckState(account, operation, p)
            }, cancellationToken);

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        Func<Account, JsonObject?> apply, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "iso8:" + operation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(p.Where(x => x.Key != "uID").OrderBy(x => x.Key, StringComparer.Ordinal)))));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var desc = apply(account);
            if (desc is null) return null;
            desc["ugi"] = CurrencyChanges.Project(account);
            var response = new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    private JsonObject? ChangeDeckState(Account account, string operation, IReadOnlyDictionary<string, string> p)
    {
            if (!Number(p, "heroGroupID", out var group)) return null;
            var hero = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == group);
            if (hero is null) return null;
            var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            if (details["isoDeckList"] is not JsonArray decks) return null;

            JsonObject? desc;
            if (operation == "UnlockIsoDeck")
            {
                if (!Number(p, "heroID", out var id) || id != hero.CharacterId) return null;
                desc = Unlock(account, details, decks, hero.CharacterId, group);
            }
            else
            {
                if (!Number(p, "isoDeckNo", out var number)) return null;
                var deck = decks.OfType<JsonObject>().SingleOrDefault(x => (long?)x["no"] == number);
                if (deck is null) return null;
                desc = operation switch
                {
                    "ChangeISODeck" => Switch(details, group, number),
                    "ChangeISOSet" => ChangeSet(account, deck, group, number, p),
                    "UseItem" when p.GetValueOrDefault("itemType") == "340" => ChooseSet(account, deck, group, number, p),
                    "UseItem" => Equip(account, hero, details, deck, number, p),
                    "UnequipISO8" => Unequip(account, deck, number, p),
                    _ => null
                };
            }
            if (desc is null) return null;
            hero.DetailsJson = details.ToJsonString();
            return desc;
    }

    private JsonObject? Equip(Account account, AccountCharacter hero, JsonObject details, JsonObject deck,
        long number, IReadOnlyDictionary<string, string> p)
    {
        if (!Number(p, "heroID", out var id) || id != hero.CharacterId || !Number(p, "isn", out var serial)
            || !Number(p, "itemType", out var type)
            || !TrySlot(deck, p, out var slots, out var slot)) return null;
        var item = FindStone(account, serial);
        if (item is null || item.ItemType != type) return null;
        var state = JsonNode.Parse(item.DetailsJson)!.AsObject();
        if ((int?)state["wear"] != 0) return null;
        var returned = item;
        var returnedState = state;
        if (slots[slot] != 0)
        {
            var old = FindStone(account, slots[slot]);
            if (old is null) return null;
            var oldState = JsonNode.Parse(old.DetailsJson)!.AsObject();
            if ((int?)oldState["wear"] != 1) return null;
            oldState["wear"] = 0;
            old.DetailsJson = oldState.ToJsonString();
            (returned, returnedState) = (old, oldState);
        }
        state["wear"] = 1;
        item.DetailsJson = state.ToJsonString();
        slots[slot] = item.InstanceId;
        deck["slots"] = string.Join(',', slots);
        details["curIsoDeckNo"] = number;
        return new JsonObject { ["itemQty"] = 1, ["isn"] = returned.InstanceId, ["slot"] = slot,
            ["lockYN"] = (int?)returnedState["lockYN"] ?? 0, ["isoDeckNo"] = number };
    }

    private JsonObject? Unequip(Account account, JsonObject deck, long number, IReadOnlyDictionary<string, string> p)
    {
        if (!TrySlot(deck, p, out var slots, out var slot)) return null;
        var item = FindStone(account, slots[slot]);
        if (item is null) return null;
        var state = JsonNode.Parse(item.DetailsJson)!.AsObject();
        if ((int?)state["wear"] != 1) return null;
        var grade = (int)content.Item(item.ItemId)!["grade"]!;
        if (!SpendCrystals(account, content.RemovalPrices[grade - 1])) return null;
        state["wear"] = 0;
        item.DetailsJson = state.ToJsonString();
        slots[slot] = 0;
        deck["slots"] = string.Join(',', slots);
        return new JsonObject { ["isn"] = item.InstanceId, ["slotNo"] = slot, ["isoDeckNo"] = number };
    }

    private JsonObject? Unlock(Account account, JsonObject details, JsonArray decks, long heroId, long group)
    {
        if ((int?)details["addIsoDeckCount"] is not { } added || added < 0 || added >= content.DeckPrices.Count
            || decks.Count != added + 1 || decks.OfType<JsonObject>().Any(x => (int?)x["no"] == added + 2)
            || !SpendCrystals(account, content.DeckPrices[added])) return null;
        var deck = new JsonObject { ["no"] = added + 2, ["slots"] = EmptySlots, ["setID"] = 5 };
        decks.Add(deck);
        details["addIsoDeckCount"] = added + 1;
        return new JsonObject { ["heroID"] = heroId, ["heroGroupID"] = group,
            ["addIsoDeckCount"] = added + 1, ["newDeck"] = deck.DeepClone() };
    }

    private static JsonObject Switch(JsonObject details, long group, long number)
    {
        details["curIsoDeckNo"] = number;
        return new JsonObject { ["heroGroupID"] = group, ["curIsoDeckNo"] = number };
    }

    private JsonObject? ChangeSet(Account account, JsonObject deck, long group, long number, IReadOnlyDictionary<string, string> p)
    {
        if ((int?)deck["setID"] is not { } current || !Number(p, "auto", out var auto) || auto is not (0 or 1)) return null;
        var targets = new HashSet<int>();
        if (auto == 1)
        {
            var text = Encoding.ASCII.GetString(Convert.FromBase64String(p.GetValueOrDefault("targetIds") ?? ""));
            foreach (var entry in text.Split(','))
            {
                if (!int.TryParse(entry, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || content.Set(id) is null) return null;
                targets.Add(id);
            }
        }
        var results = new List<int>();
        long price = 0;
        // One automatic batch is up to 20 attempts in the captured callback; the
        // client can submit another batch. There is no account-wide attempt cap.
        for (var i = 0; i < (auto == 1 ? 20 : 1); i++)
        {
            var rule = content.Set(current);
            if (rule is null || content.SetChanges((int)rule["change_id"]!) is not { Count: > 0 } choices) return null;
            price = checked(price + (long)rule["change_price"]!);
            var roll = draw(choices.Sum(x => (int)x!["weight"]!));
            var selected = choices.First(x => (roll -= (int)x!["weight"]!) < 0);
            current = (int)selected!["set_id"]!;
            results.Add(current);
            if (targets.Contains(current)) break;
        }
        var coin = CurrencyChanges.Spend(account, "gcoin", price);
        deck["setID"] = current;
        var desc = new JsonObject { ["spendCoin"] = price, ["discm"] = new JsonArray(),
            ["tc"] = results.Count, ["acs"] = targets.Contains(current) ? 1 : 0,
            ["heroGroupID"] = group, ["newSetID"] = current, ["isoDeckNo"] = number, ["coin"] = coin };
        if (auto == 1) desc["changeResult"] = string.Join(',', results);
        return desc;
    }

    private JsonObject? ChooseSet(Account account, JsonObject deck, long group, long number, IReadOnlyDictionary<string, string> p)
    {
        if (!Number(p, "isn", out var serial) || !Number(p, "targetSetID", out var target) || target > int.MaxValue
            || content.Set((int)target)?["item_types"] is not JsonArray { Count: 8 }) return null;
        var ticket = account.Items.SingleOrDefault(x => x.InstanceId == serial && x.ItemType == 340 && x.Quantity > 0);
        if (ticket is null || (int?)content.Item(ticket.ItemId)?["item_type"] != 340) return null;
        var spent = InventoryChanges.Consume(account, ticket, 1);
        deck["setID"] = target;
        return new JsonObject { ["isn"] = serial, ["heroGroupID"] = group, ["newSetID"] = target,
            ["qty"] = spent.Quantity, ["isoDeckNo"] = number };
    }

    private AccountItem? FindStone(Account account, long serial)
    {
        if (serial <= 0) return null;
        var row = account.Items.SingleOrDefault(x => x.InstanceId == serial);
        return row is { Quantity: 1 } && IsIso8(row.ItemType) && (int?)content.Item(row.ItemId)?["item_type"] == row.ItemType
            ? row : null;
    }

    private static bool TrySlot(JsonObject deck, IReadOnlyDictionary<string, string> p, out long[] slots, out int slot)
    {
        slots = [];
        slot = 0;
        if (!Number(p, "slotNo", out var index) || (string?)deck["slots"] is not { } raw) return false;
        var fields = raw.Split(',');
        if (fields.Length != 8 || index >= fields.Length) return false;
        slots = new long[fields.Length];
        for (var i = 0; i < fields.Length; i++)
            if (!long.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out slots[i])) return false;
        slot = (int)index;
        return true;
    }

    private static bool SpendCrystals(Account account, long price)
    {
        var free = account.Balances.Single(x => x.Resource == "gcashFree").Amount;
        var paid = account.Balances.Single(x => x.Resource == "gcashPay").Amount;
        var fromFree = Math.Min(free, price);
        if (paid < price - fromFree) return false;
        CurrencyChanges.Spend(account, "gcashFree", fromFree);
        CurrencyChanges.Spend(account, "gcashPay", price - fromFree);
        return true;
    }

    private static bool Number(IReadOnlyDictionary<string, string> p, string key, out long result) =>
        long.TryParse(p.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out result);
}
