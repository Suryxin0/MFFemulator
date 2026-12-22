using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

// Uru are fungible inventory stacks; an equipped unit is represented by
// the gear slot's item ID. Amplification is a property of that slot.
public sealed class UruService(IHeroGrowthAccountStore accounts, UruContent content, EquipmentContent equipment, UruComposeContent compose,
    Func<int, int>? random = null)
{
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private readonly IReadOnlyDictionary<int, UruComposePool> composePools = content.ComposeCandidates.ToDictionary(x => x.Pool);

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        CancellationToken cancellationToken = default) => ExecuteAsync(session, operation, p, account => operation switch
        {
            "EquipUru" => Equip(account, p),
            "UnequipUru" => Unequip(account, p),
            "AMPUru" => Amplify(account, p, false),
            "UseItem" when p.GetValueOrDefault("itemType") == UruContent.TicketType.ToString(CultureInfo.InvariantCulture)
                => Amplify(account, p, true),
            "AwakenUru" => Awaken(account, p, false),
            "AwakenEquipUru" => Awaken(account, p, true),
            "AutoComposeUru" => ComposeInventory(account, p, false),
            "BatchComposeUru" => ComposeInventory(account, p, true),
            "ComposeEquipUru" => ComposeEquipped(account, p),
            _ => null,
        }, cancellationToken);

    public Task<JsonObject?> SetLockAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        long serial, bool locked, CancellationToken cancellationToken = default) =>
        ExecuteAsync(session, operation, p, account => SetLock(account, serial, locked), cancellationToken);

    public Task<JsonObject?> SellAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        IReadOnlyDictionary<long, long> quantities, CancellationToken cancellationToken = default) =>
        ExecuteAsync(session, operation, p, account => Sell(account, quantities), cancellationToken);

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        Func<Account, JsonObject?> mutate, CancellationToken cancellationToken)
        => accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "uru:" + operation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(p.Where(x => x.Key != "uID").OrderBy(x => x.Key, StringComparer.Ordinal)))));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            if (mutate(account) is not { } desc) return null;
            desc["ugi"] = CurrencyChanges.Project(account);
            var receipt = new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = receipt.ToJsonString() });
            return receipt;
        }, cancellationToken);

    private JsonObject? Equip(Account account, IReadOnlyDictionary<string, string> p)
    {
        var target = ResolveGear(account, p);
        if (target is null || !N(p, "slotNo", out var position) || position < 0 ||
            position >= target.Rule.UnlockUruSlot || position >= target.Slots.Count ||
            !L(p, "isn", out var serial) || Find(account, serial) is not { } item) return null;
        var slot = target.Slots[position]!.AsObject();
        var previousId = (int?)slot["id"] ?? 0;
        var previous = content.Items.GetValueOrDefault(previousId);
        if (previousId != 0 && previous is null) return null;
        var result = GearReply(target);
        result["slotNo"] = position; result["isn"] = serial;
        if (previousId != item.Definition.Id)
        {
            var change = Consume(account, item.Row, 1);
            if (previous is not null)
            {
                var updates = new JsonArray(change);
                foreach (var returned in InventoryChanges.Add(account, previous.Id, previous.Type, previous.Stack, 1))
                    updates.Add(Project(returned));
                result["updateItemList"] = updates;
            }
            slot["id"] = item.Definition.Id;
            target.Save();
        }
        result["qty"] = item.Row.Quantity;
        result["uru"] = target.Slots.DeepClone();
        return result;
    }

    private JsonObject? Unequip(Account account, IReadOnlyDictionary<string, string> p)
    {
        var target = ResolveGear(account, p);
        if (target is null || !N(p, "slotNo", out var position) || position < 0 || position >= target.Slots.Count)
            return null;
        var slot = target.Slots[position]!.AsObject();
        if ((int?)slot["id"] is not { } id || !content.Items.TryGetValue(id, out var row) ||
            row.Unequip is not { } price || !CurrencyChanges.TrySpendCrystals(account, price))
            return null;

        var returned = InventoryChanges.Add(account, row.Id, row.Type, row.Stack, 1).Single();
        slot["id"] = 0;
        target.Save();
        var result = GearReply(target);
        result["slotNo"] = position; result["isn"] = returned.InstanceId;
        result["itemID"] = row.Id; result["qty"] = returned.Quantity;
        return result;
    }

    private JsonObject? Amplify(Account account, IReadOnlyDictionary<string, string> p, bool ticket)
    {
        var target = ResolveGear(account, p);
        if (target is null) return null;
        var result = GearReply(target);
        var loops = new JsonArray();
        if (ticket)
        {
            if (!L(p, "isn", out var serial) || FindStack(account, serial) is not { } selected ||
                selected.ItemType != UruContent.TicketType || !content.Tickets.Contains(selected.ItemId)) return null;
            ApplyAmp(target.Slots, Enumerable.Range(0, target.Slots.Count).ToArray());
            result["updateItemList"] = new JsonArray(Consume(account, selected, 1));
            loops.Add(new JsonObject { ["data"] = string.Join(',', Enumerable.Range(0, target.Slots.Count)), ["loop"] = 1 });
        }
        else
        {
            if (!N(p, "cnt", out var count) || (count != 1 && count != content.AmpBatch)) return null;
            CurrencyChanges.Spend(account, "gcoin", checked(content.AmpCoin * count));
            var best = target.Slots.Count(s => (bool?)s?["amp"] == true);
            var accepted = false;
            for (var i = 1; i <= count; i++)
            {
                var pick = draw(UruContent.ProbabilityScale);
                var pattern = content.Amp.First(x => (pick -= x.Weight) < 0);
                loops.Add(new JsonObject { ["data"] = string.Join(',', pattern.Slots), ["loop"] = i });
                if (pattern.Slots.Count >= best)
                {
                    best = pattern.Slots.Count;
                    ApplyAmp(target.Slots, pattern.Slots);
                    accepted = true;
                }
            }
            result["totalLoop"] = loops.Count;
            result["changed"] = accepted;
        }

        target.Save();
        result["loopRet"] = loops; result["uru"] = target.Slots.DeepClone();
        return result;
    }

    private JsonObject? Awaken(Account account, IReadOnlyDictionary<string, string> p, bool equipped)
    {
        if (!L(p, "materialUruIsn", out var materialSerial) || Find(account, materialSerial) is not { } material) return null;
        UruItem? definition;
        AccountItem? inventoryTarget = null;
        GearState? gear = null;
        JsonObject? slot = null;
        var position = -1;
        if (equipped)
        {
            gear = ResolveGear(account, p, "equipmentType");
            if (gear is null || !N(p, "slot", out position) || position < 0 || position >= gear.Slots.Count) return null;
            slot = gear.Slots[position]!.AsObject();
            definition = content.Items.GetValueOrDefault((int?)slot["id"] ?? 0);
        }
        else
        {
            if (!L(p, "targetUruIsn", out var targetSerial) || Find(account, targetSerial) is not { } target) return null;
            if (targetSerial == materialSerial && target.Row.Quantity < 2) return null;
            inventoryTarget = target.Row;
            definition = target.Definition;
        }

        if (definition is null || definition.AwakenGroup == 0 ||
            !content.Awaken.TryGetValue($"{definition.AwakenGroup}:{material.Definition.Type}:{material.Definition.Grade}", out var rule))
            return null;
        var dust = account.Items.Where(x => x.ItemId == rule.Dust && x.ItemType == rule.DustType && x.Quantity > 0)
            .OrderBy(x => x.InstanceId).ToArray();
        if (dust.Sum(x => x.Quantity) < rule.Quantity) return null;
        var rolled = draw(UruContent.ProbabilityScale);
        var destination = rolled < rule.Chance ? definition.Jackpot :
            definition.Grade == 6 ? definition.Next : definition.Id;

        CurrencyChanges.Spend(account, "gcoin", rule.Coin);
        var updates = new Dictionary<long, JsonObject>();
        void Change(JsonObject row) => updates[(long)row["isn"]!] = row;
        var remaining = rule.Quantity;
        foreach (var stack in dust)
        {
            var take = Math.Min(remaining, stack.Quantity);
            if (take == 0) break;
            Change(Consume(account, stack, take));
            remaining -= take;
        }
        Change(Consume(account, material.Row, 1));

        if (gear is not null && slot is not null)
        {
            slot["id"] = destination;
            gear.Save();
            var equippedReply = GearReply(gear);
            equippedReply["slotNo"] = position;
            equippedReply["uru"] = gear.Slots.DeepClone();
            equippedReply["updateItemList"] = ToArray(updates.Values);
            return equippedReply;
        }

        if (destination != definition.Id)
        {
            Change(Consume(account, inventoryTarget!, 1));
            var earned = content.Items[destination];
            foreach (var item in InventoryChanges.Add(account, earned.Id, earned.Type, earned.Stack, 1))
                Change(Project(item));
        }
        return new JsonObject
        {
            ["attachList"] = new JsonArray(new JsonObject { ["hl"] = 0, ["ahgi"] = 0, ["cx"] = 0,
                ["jp"] = 0, ["qty"] = 1, ["type"] = 100, ["value"] = destination }),
            ["updateItemList"] = ToArray(updates.Values),
        };
    }

    private JsonObject? SetLock(Account account, long serial, bool locked)
    {
        if (Find(account, serial) is not { } item) return null;
        var details = JsonNode.Parse(item.Row.DetailsJson)!.AsObject();
        var value = locked ? 1 : 0;
        details["lockYN"] = value; item.Row.DetailsJson = details.ToJsonString();
        return new JsonObject { ["isn"] = serial, ["lockYN"] = value };
    }

    private JsonObject? ComposeInventory(Account account, IReadOnlyDictionary<string, string> p, bool batch)
    {
        if (!N(p, "count", out var count) || count < 1 || count > content.ComposeMax) return null;
        var required = checked((long)content.ComposeMaterialCount * count);
        UruComposeWeights? weights;
        var taken = new Dictionary<AccountItem, long>();
        if (batch)
        {
            if (!N(p, "grade", out var grade) || !compose.Batch.TryGetValue(grade, out weights)) return null;
            var available = account.Items.Where(x => x.ItemType == 108 && x.Quantity > 0 &&
                    content.Items.GetValueOrDefault(x.ItemId)?.Grade == grade && IsInBag(x))
                .OrderBy(x => x.ItemId).ThenBy(x => x.InstanceId).ToArray();
            if (available.Sum(x => x.Quantity) < required) return null;
            // Approved local tie-break, not an assertion about the official
            // server's internal order: distribute across available stacks.
            var unsettled = new Queue<AccountItem>(available);
            for (long i = 0; i < required; i++)
            {
                var item = unsettled.Dequeue();
                var n = taken.GetValueOrDefault(item) + 1;
                taken[item] = n;
                if (n < item.Quantity) unsettled.Enqueue(item);
            }
        }
        else
        {
            if (!L(p, "isn", out var serial) || Find(account, serial) is not { } stack || stack.Row.Quantity < required ||
                !compose.Same.TryGetValue(stack.Definition.Id, out weights)) return null;
            taken.Add(stack.Row, required);
        }

        var pool = composePools[weights.Pool];
        var price = checked(pool.Coin * count);
        if (!PayComposeGold(account, price)) return null;
        var outcomes = new Dictionary<int, int>();
        for (var i = 0; i < count; i++)
        {
            var result = RollCompose(weights);
            outcomes[result] = outcomes.GetValueOrDefault(result) + 1;
        }

        var attaches = new JsonArray(outcomes.Select(pair => (JsonNode)Attachment(pool, pair.Key, pair.Value)).ToArray());
        var updates = new Dictionary<long, JsonObject>();
        var inputs = new JsonArray();
        foreach (var (item, countTaken) in taken)
        {
            inputs.Add(new JsonObject { ["isn"] = item.InstanceId, ["qty"] = countTaken });
            var returned = Math.Min(countTaken, outcomes.GetValueOrDefault(item.ItemId));
            if (returned > 0) outcomes[item.ItemId] -= (int)returned;
            if (countTaken != returned) InventoryChanges.Consume(account, item, countTaken - returned);
            updates[item.InstanceId] = Project(item);
        }
        foreach (var (id, quantity) in outcomes)
        {
            var item = content.Items[id];
            foreach (var row in InventoryChanges.Add(account, id, item.Type, item.Stack, quantity))
                updates[row.InstanceId] = Project(row);
        }
        Story.EpicQuestActivities.Record(account, Story.EpicQuestActivity.UruCombined, count);
        AchievementEvent.Record(account, AchievementActivity.CombineUru, amount: count);
        return new JsonObject
        {
            ["materialItemList"] = inputs, ["attachList"] = attaches, ["updateItemList"] = ToArray(updates.Values),
        };
    }

    private JsonObject? ComposeEquipped(Account account, IReadOnlyDictionary<string, string> p)
    {
        var gear = ResolveGear(account, p);
        if (gear is null || !N(p, "slotNo", out var position) || position < 0 || position >= gear.Slots.Count ||
            !N(p, "count", out var count) || count < 1 || count > content.ComposeMax) return null;
        var slot = gear.Slots[position]!.AsObject();
        var id = (int?)slot["id"] ?? 0;
        if (!compose.Same.TryGetValue(id, out var weights)) return null;
        var definition = content.Items[id];
        var pool = composePools[weights.Pool];
        var stacks = account.Items.Where(x => x.ItemId == id && x.ItemType == definition.Type &&
                x.Quantity > 0 && IsInBag(x)).OrderBy(x => x.InstanceId).ToArray();
        var outcomes = new Dictionary<int, int>();
        var inputs = new JsonArray();
        var updates = new JsonArray();
        var accepted = false;
        var attempts = 0;
        foreach (var row in stacks)
        {
            var used = 0;
            // Worn Uru provides the target. Each attempt spends one copy in
            // the bag, not two as on the ordinary inventory path.
            while (used < row.Quantity && attempts < count && PayComposeGold(account, pool.Coin))
            {
                var result = RollCompose(weights);
                outcomes[result] = outcomes.GetValueOrDefault(result) + 1;
                used++; attempts++;
                if (pool.Items[result].Jp > 1)
                {
                    slot["id"] = result;
                    accepted = true;
                    break;
                }
            }
            if (used > 0)
            {
                inputs.Add(new JsonObject { ["isn"] = row.InstanceId, ["qty"] = used });
                updates.Add(Consume(account, row, used));
            }
            if (accepted || attempts == count || used == 0) break;
        }
        if (attempts == 0) return null;
        Story.EpicQuestActivities.Record(account, Story.EpicQuestActivity.UruCombined, attempts);
        AchievementEvent.Record(account, AchievementActivity.CombineUru, amount: attempts);
        gear.Save();
        var response = GearReply(gear);
        response["slotNo"] = position; response["success"] = accepted;
        response["materialItemList"] = inputs; response["updateItemList"] = updates;
        response["attachList"] = new JsonArray(outcomes.OrderByDescending(x => pool.Items[x.Key].Jp)
            .Select(pair => (JsonNode)Attachment(pool, pair.Key, pair.Value)).ToArray());
        response["uru"] = gear.Slots.DeepClone();
        return response;
    }

    private int RollCompose(UruComposeWeights weights)
    {
        var value = draw(UruContent.ProbabilityScale);
        return weights.Outcomes.First(x => (value -= x.Weight) < 0).Id;
    }

    private static JsonObject Attachment(UruComposePool pool, int id, int count)
    {
        var display = pool.Items[id];
        return new JsonObject { ["hl"] = display.Hl, ["ahgi"] = 0, ["cx"] = 0, ["jp"] = display.Jp,
            ["qty"] = count, ["type"] = 100, ["value"] = id };
    }

    private static bool PayComposeGold(Account account, long price)
    {
        if (account.Balances.Single(x => x.Resource == "gcoin").Amount < price) return false;
        CurrencyChanges.Spend(account, "gcoin", price);
        return true;
    }

    private JsonObject? Sell(Account account, IReadOnlyDictionary<long, long> requested)
    {
        if (requested.Count == 0) return null;
        var selected = new List<(AccountItem Item, long Quantity)>();
        long proceeds = 0;
        foreach (var (serial, count) in requested)
        {
            if (Find(account, serial) is not { } item || count <= 0 || count > item.Row.Quantity) return null;
            proceeds = checked(proceeds + count * item.Definition.Sell);
            selected.Add((item.Row, count));
        }
        var sold = new JsonArray();
        foreach (var (item, count) in selected)
        {
            var changed = InventoryChanges.Consume(account, item, count);
            sold.Add(new JsonObject { ["itemISN"] = changed.InstanceId, ["itemQty"] = changed.Quantity });
        }
        return new JsonObject { ["success"] = sold, ["fail"] = new JsonArray(),
            ["coin"] = CurrencyChanges.Add(account, "gcoin", proceeds) };
    }

    private GearState? ResolveGear(Account account, IReadOnlyDictionary<string, string> p, string slotField = "equipType")
    {
        if (!N(p, "heroGroupID", out var group) || !N(p, slotField, out var type)) return null;
        foreach (var hero in account.Characters)
        {
            var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            if ((int?)details["gid"] != group || details["equipments"] is not JsonArray gears) continue;
            var gear = gears.OfType<JsonObject>().SingleOrDefault(x => (int?)x["type"] == type);
            if (gear is null || !equipment.Equipment.TryGetValue((int?)gear["id"] ?? 0, out var rule) ||
                rule.Group != group || rule.Slot != type || gear["uru"] is not JsonArray slots ||
                slots.Count != content.SlotCount || slots.Any(s => s is not JsonObject)) return null;
            return new GearState(hero, details, slots, rule);
        }
        return null;
    }

    private static void ApplyAmp(JsonArray slots, IReadOnlyList<int> active)
    {
        for (var i = 0; i < slots.Count; i++) slots[i]!["amp"] = active.Contains(i);
    }

    private UruStack? Find(Account account, long serial) =>
        FindStack(account, serial) is { } row && content.Items.TryGetValue(row.ItemId, out var definition) &&
        row.ItemType == definition.Type && IsInBag(row)
            ? new UruStack(row, definition) : null;

    private static bool IsInBag(AccountItem item) => (int?)JsonNode.Parse(item.DetailsJson)?["wear"] != 1;

    private static AccountItem? FindStack(Account account, long serial) =>
        serial > 0 ? account.Items.SingleOrDefault(x => x.InstanceId == serial && x.Quantity > 0) : null;

    private static JsonObject GearReply(GearState gear) => new() {
        ["heroGroupID"] = gear.Rule.Group, ["equipType"] = gear.Rule.Slot,
    };

    private static JsonObject Consume(Account account, AccountItem item, long count)
    {
        InventoryChanges.Consume(account, item, count);
        return Project(item);
    }

    private static JsonObject Project(AccountItem item)
    {
        var row = JsonNode.Parse(item.DetailsJson)!.AsObject();
        row["isn"] = item.InstanceId; row["id"] = item.ItemId; row["type"] = item.ItemType; row["qty"] = item.Quantity;
        return row;
    }

    private static JsonArray ToArray(IEnumerable<JsonObject> rows) => new(rows.Cast<JsonNode>().ToArray());
    private static bool N(IReadOnlyDictionary<string, string> p, string key, out int value) =>
        int.TryParse(p.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    private static bool L(IReadOnlyDictionary<string, string> p, string key, out long value) =>
        long.TryParse(p.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private sealed record UruStack(AccountItem Row, UruItem Definition);
    private sealed record GearState(AccountCharacter Hero, JsonObject Details, JsonArray Slots, EquipmentDefinition Rule)
    {
        public void Save() => Hero.DetailsJson = Details.ToJsonString();
    }
}
