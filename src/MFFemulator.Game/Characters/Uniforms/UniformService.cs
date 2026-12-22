using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed class UniformService(IHeroGrowthAccountStore accounts, UniformContent content, UniformShopContent shop,
    HigherGrowthContent heroes, ItemIndexContent items, Func<int, int, int>? random = null, SquadService? squads = null,
    Func<UniformShopContent>? effectiveShop = null)
{
    private readonly Func<int, int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private readonly IReadOnlyDictionary<int, UniformRule> byItem = content.Upgrades.Values.ToDictionary(x => x.Item);
    private readonly IReadOnlyDictionary<(int Group, int Tier, int Grade, int Uniform), HigherHero[]> variants = heroes.Heroes.Values
        .GroupBy(x => (x.Group, x.Tier, x.Grade, x.Uniform)).ToDictionary(g => g.Key, g => g.ToArray());
    private readonly IReadOnlyDictionary<int, int> itemTypes = items.Items.ToDictionary(i => i.ItemId, i => i.ItemType);
    private UniformShopContent Shop => effectiveShop?.Invoke() ?? shop;

    public static bool HandlesItem(int type) => type is 303 or 317 or 318 or 334 or 335;
    public const string FirstPurchaseField = "isFirstPurchasePriceCostume";
    public static bool FirstPriceEligible(Account account)
    {
        var flag = account.Progress.SingleOrDefault(x => x.Name == FirstPurchaseField);
        // Preserve the existing 12.4.1 Login2 baseline when no authoritative
        // value was saved. Reading that baseline must not write an old account.
        return flag is null || (int?)JsonNode.Parse(flag.ValueJson) == 1;
    }

    public bool IsUniformGoods(IReadOnlyDictionary<string, string> p) =>
        N(p, "goodsID", out var id) && Shop.Goods.ContainsKey(id);

    internal bool MeetsCollectionRequirement(Account account, int requiredItem, int heroGroup, int ownedItem, long now) =>
        byItem.TryGetValue(requiredItem, out var required) &&
        AccountProgressFragments.Read(account, "costumeInfo") is JsonArray state &&
        Find(state, heroGroup, ownedItem, now) is { } owned &&
        owned.Rule.Group == required.Group && owned.Rule.Grade >= required.Grade;

    internal JsonObject? GrantReward(Account account, int itemId, long now)
    {
        var rule = byItem[itemId];
        var state = AccountProgressFragments.Read(account, "costumeInfo")?.AsArray() ?? new JsonArray();
        if (OwnedGroup(state, rule.Group, now) is not null) return null;
        var owned = new JsonObject { ["gid"] = rule.HeroGroup, ["cosGrade"] = 1, ["cosID"] = rule.Item,
            ["cosExp"] = 0, ["cosGID"] = rule.Group, ["cosOpts"] = "", ["equipYN"] = 0 };
        state.Add(owned);
        AccountProgressFragments.Save(account, "costumeInfo", state);
        return owned.DeepClone().AsObject();
    }

    internal bool TryGrantCollectionReward(Account account, int itemId, long now, out bool awarded)
    {
        awarded = false;
        var rule = byItem[itemId];
        var saved = AccountProgressFragments.Read(account, "costumeInfo");
        if (saved is not JsonArray && account.Progress.Any(row => row.Name == "costumeInfo")) return false;
        var state = saved as JsonArray ?? new JsonArray();
        if (OwnedGroup(state, rule.Group, now) is not null) return true;
        var first = content.At(rule.Group, 1)!;
        var row = new JsonObject
        {
            ["gid"] = first.HeroGroup, ["cosGrade"] = first.Grade, ["cosID"] = first.Item,
            ["cosExp"] = 0, ["cosGID"] = first.Group, ["cosOpts"] = "", ["equipYN"] = 0,
        };
        state.Add(row);
        if (rule.Grade > first.Grade && !Promote(account, state, new(row, first), rule.Grade, now)) return false;
        AccountProgressFragments.Save(account, "costumeInfo", state);
        awarded = true;
        return true;
    }

    internal bool SupportsReward(int itemId) => byItem.ContainsKey(itemId);

    internal JsonObject? CollectionRewardCostume(Account account, int itemId, long now) =>
        byItem.TryGetValue(itemId, out var rule) && AccountProgressFragments.Read(account, "costumeInfo") is JsonArray state
            ? Find(state, rule.HeroGroup, itemId, now)?.Value.DeepClone().AsObject() : null;

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "uniform:" + operation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(p.Where(x => x.Key != "uID").OrderBy(x => x.Key, StringComparer.Ordinal)))));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();

            var fragment = account.Progress.SingleOrDefault(x => x.Name == "costumeInfo");
            var stored = fragment is null ? null : JsonNode.Parse(fragment.ValueJson);
            if (fragment is not null && stored is not JsonArray) return null;
            var state = stored as JsonArray ?? new JsonArray();
            var before = operation is "BuyGoods" or "UpgradeCostume" or "UseItem" ? squads?.Project(account, now) : null;
            var desc = operation switch
            {
                "EquipCostume" => Equip(account, state, p, now),
                "UpgradeCostume" => PromoteMaterials(account, state, p, now),
                "ChangeCostumeOption" => ChangeOption(account, state, p, now),
                "BuyGoods" => Buy(account, state, p, now),
                "UseItem" when N(p, "itemType", out var kind) && kind == 303 => UseChips(account, state, p, now),
                "UseItem" when N(p, "itemType", out var kind) && HandlesItem(kind) => PromoteTicket(account, state, p, kind, now),
                _ => null,
            };
            if (desc is null) return null;
            // An old account with an unknown list can remove its active costume
            // or acquire new ownership; never import compatibility display rows.
            if (fragment is not null) fragment.ValueJson = state.ToJsonString();
            else if (state.Count != 0) account.Progress.Add(new AccountProgress
                { AccountId = account.Id, Name = "costumeInfo", ValueJson = state.ToJsonString() });
            if (squads?.Changes(account, now, before) is { } changed) desc["updateSquadList"] = changed;
            var reply = Reply(now, desc);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = reply.ToJsonString() });
            return reply;
        }, cancellationToken);

    private JsonObject? Equip(Account account, JsonArray state, IReadOnlyDictionary<string, string> p, long now)
    {
        if (!L(p, "heroID", out var oldId) || !N(p, "heroGroupID", out var group) ||
            !N(p, "costumeID", out var costumeId) || costumeId < 0) return null;
        var owned = costumeId == 0 ? null : Find(state, group, costumeId, now);
        if (costumeId != 0 && owned is null) return null;
        var plan = Outfit(account, group, oldId, owned?.Rule.Group ?? 0, costumeId);
        if (plan is null) return null;
        var deck = ApplyOutfit(account, state, owned?.Value, plan);
        return new JsonObject
        {
            ["gid"] = group, ["cosID"] = costumeId, ["id"] = plan.Target.Id,
            ["skill"] = plan.Details["skill"]!.DeepClone(), ["deck"] = deck,
            ["ugi"] = CurrencyChanges.Project(account),
        };
    }

    private JsonObject? Buy(Account account, JsonArray state, IReadOnlyDictionary<string, string> p, long now)
    {
        if (!N(p, "goodsID", out var id) || !Shop.Goods.TryGetValue(id, out var offer) || !offer.IsOpen(now) ||
            content.At(offer.Group, 1) is not { } rule ||
            OwnedGroup(state, offer.Group, now) is not null) return null;
        var amountFields = new[] { "purchseQty", "fpPurchseQty" }.Where(p.ContainsKey).ToArray();
        if (amountFields.Length > 0 && (amountFields.Any(k => !N(p, k, out var n) || n is < 0 or > 1) ||
            !amountFields.Any(k => N(p, k, out var n) && n == 1))) return null;

        var plan = Outfit(account, rule.HeroGroup, null, rule.Group, rule.Item);
        if (plan is null) return null;

        var synergy = content.Synergy.TryGetValue(offer.Group, out var partner) && OwnedGroup(state, partner, now) is not null;
        // The regular uniform token follows its fixed item tariff, not the
        // displayed crystal synergy discount.
        var (cost, first) = offer.PriceType == 100 && offer.PriceItem == content.UniformToken
            ? (offer.Price, false) : offer.Quote(now, FirstPriceEligible(account), synergy ? content.SynergyDiscount : 0);
        var changed = new List<AccountItem>();
        if (offer.PriceType == 1)
        {
            if (!CurrencyChanges.TrySpendCrystals(account, cost)) return null;
        }
        else if (offer.PriceType == 2)
        {
            if (account.Balances.Single(x => x.Resource == "gcoin").Amount < cost) return null;
            CurrencyChanges.Spend(account, "gcoin", cost);
        }
        else
        {
            if (!itemTypes.TryGetValue(offer.PriceItem, out var type)) return null;
            var stacks = account.Items.Where(x => x.ItemId == offer.PriceItem && x.ItemType == type && x.Quantity > 0)
                .OrderBy(x => x.InstanceId).ToArray();
            if (stacks.Sum(x => x.Quantity) < cost) return null;
            foreach (var stack in stacks)
            {
                var amount = Math.Min(stack.Quantity, cost);
                if (amount == 0) break;
                InventoryChanges.Consume(account, stack, amount); changed.Add(stack); cost -= amount;
            }
        }

        var uniform = new JsonObject { ["gid"] = rule.HeroGroup, ["cosGrade"] = 1, ["cosID"] = rule.Item,
            ["cosExp"] = 0, ["cosGID"] = rule.Group, ["cosOpts"] = "", ["equipYN"] = 0 };
        state.Add(uniform);
        var deck = ApplyOutfit(account, state, uniform, plan);
        var linked = new JsonArray();
        foreach (var worn in state.OfType<JsonObject>())
        {
            if (Read(worn, now) is not { } row || Options(row) is not { } options) continue;
            var updated = false;
            for (var i = 0; i < options.Length; i++)
                if (options[i] == "0-0-0" && content.At(row.Rule.Group, i + 1)?.RequiredUniform == rule.Group)
                {
                    options[i] = Roll(content.At(row.Rule.Group, i + 2)!);
                    updated = true;
                }
            if (!updated) continue;
            worn["cosOpts"] = string.Join(',', options);
            linked.Add(new JsonObject { ["gid"] = row.Rule.HeroGroup, ["cosID"] = row.Rule.Item,
                ["cosOpts"] = worn["cosOpts"]!.DeepClone() });
        }

        var acquired = uniform.DeepClone().AsObject();
        acquired.Remove("cosGID");
        acquired["upCosList"] = linked.Count == 0 ? null : linked;
        acquired["hero"] = new JsonObject { ["gid"] = rule.HeroGroup,
            ["id"] = plan.Target.Id, ["skill"] = plan.Details["skill"]!.DeepClone() };
        acquired["deck"] = deck;
        var balances = CurrencyChanges.Project(account);
        if (first)
        {
            var flag = account.Progress.SingleOrDefault(x => x.Name == FirstPurchaseField);
            if (flag is not null) flag.ValueJson = "0";
            else account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = FirstPurchaseField, ValueJson = "0" });
        }
        var desc = new JsonObject
        {
            ["goodsID"] = id, ["goodsQty"] = 1, ["purchaseQty"] = 1, ["boughtGoodsID"] = id,
            [FirstPurchaseField] = FirstPriceEligible(account) ? 1 : 0, ["ugi"] = balances, ["coin"] = balances["gcoin"]!.DeepClone(),
            ["newCostume"] = new JsonArray(acquired), ["syusl"] = new JsonArray(uniform.DeepClone()),
            ["attachedItemList"] = new JsonArray(new JsonObject
                { ["hl"] = 0, ["orderID"] = 0, ["qty"] = 1, ["id"] = 0, ["type"] = 700, ["value"] = rule.Group }),
        };
        if (changed.Count > 0)
        {
            var rows = new JsonArray(changed.Select(x =>
            {
                var value = JsonNode.Parse(x.DetailsJson)!.AsObject();
                value["isn"] = x.InstanceId; value["id"] = x.ItemId; value["type"] = x.ItemType; value["qty"] = x.Quantity;
                return (JsonNode)value;
            }).ToArray());
            desc["item"] = rows; desc["updateItemList"] = rows.DeepClone();
        }
        return desc;
    }

    private JsonObject? UseChips(Account account, JsonArray state, IReadOnlyDictionary<string, string> p, long now)
    {
        if (p.GetValueOrDefault("type") != "1" || !L(p, "cnt", out var total) || total <= 0 ||
            !GrowthMaterials.TryDecode(p.GetValueOrDefault("data"), out var value)) return null;
        var selected = new Dictionary<long, long>();
        OwnedUniform? uniform = null;
        foreach (var entry in value.Split(','))
        {
            var parts = entry.Split('-');
            if (parts.Length != 4 || !int.TryParse(parts[0], out var group) || !int.TryParse(parts[1], out var costume) ||
                !long.TryParse(parts[2], out var serial) || serial <= 0 || !long.TryParse(parts[3], out var qty) ||
                qty <= 0 || qty > int.MaxValue) return null;
            uniform ??= Find(state, group, costume, now);
            if (uniform is null || uniform.Rule.Item != costume || uniform.Rule.HeroGroup != group) return null;
            selected[serial] = checked(selected.GetValueOrDefault(serial) + qty);
        }
        if (uniform is null || uniform.Rule.Exp <= 0 || selected.Values.Sum() != total ||
            (long?)uniform.Value["cosExp"] is not { } exp || exp >= uniform.Rule.Exp) return null;
        var stacks = new List<(AccountItem Item, long Quantity)>();
        long gained = 0;
        foreach (var (serial, qty) in selected)
        {
            var stack = Stack(account, serial);
            if (stack is null || stack.ItemType != 303 || stack.Quantity < qty ||
                !content.Consumables.TryGetValue(stack.ItemId, out var chip) || chip.Type != 303) return null;
            stacks.Add((stack, qty));
            gained = Math.Min(uniform.Rule.Exp, checked(gained + qty * chip.Value));
        }
        uniform.Value["cosExp"] = Math.Min(uniform.Rule.Exp, checked(exp + gained));
        var changes = stacks.Select(x => InventoryChanges.Consume(account, x.Item, x.Quantity));
        return new JsonObject { ["cos"] = uniform.Value.DeepClone(), ["item"] = ItemRows(changes, false),
            ["ugi"] = CurrencyChanges.Project(account) };
    }

    private JsonObject? PromoteMaterials(Account account, JsonArray state, IReadOnlyDictionary<string, string> p, long now)
    {
        var uniform = Requested(state, p, now);
        if (uniform is null || uniform.Rule.Exp <= 0 || (long?)uniform.Value["cosExp"] is not { } exp ||
            exp < uniform.Rule.Exp || !GrowthMaterials.TryDecode(p.GetValueOrDefault("mtrl"), out var value))
            return null;
        var entries = value.Split(',');
        if (entries.Length != uniform.Rule.Materials.Count) return null;
        var spend = new Dictionary<AccountItem, long>();
        for (var i = 0; i < entries.Length; i++)
        {
            var parts = entries[i].Split('-');
            var rule = uniform.Rule.Materials[i];
            if (parts.Length != 2 || !long.TryParse(parts[0], out var serial) || !long.TryParse(parts[1], out var qty) ||
                qty != rule.Count) return null;
            if (rule.Id == 0) { if (serial != 0) return null; continue; }
            var item = Stack(account, serial);
            if (item is null || item.ItemId != rule.Id || !itemTypes.TryGetValue(rule.Id, out var type) || item.ItemType != type)
                return null;
            var combined = checked(spend.GetValueOrDefault(item) + qty);
            if (item.Quantity < combined) return null;
            spend[item] = combined;
        }
        if (!Promote(account, state, uniform, uniform.Rule.Grade + 1, now)) return null;
        CurrencyChanges.Spend(account, "gcoin", uniform.Rule.Coin);
        return PromotionResult(account, uniform, spend.Select(x => InventoryChanges.Consume(account, x.Key, x.Value)), true);
    }

    private JsonObject? PromoteTicket(Account account, JsonArray state, IReadOnlyDictionary<string, string> p, int kind, long now)
    {
        var uniform = Requested(state, p, now);
        if (uniform is null || !L(p, "isn", out var serial)) return null;
        var item = Stack(account, serial);
        if (item is null || item.ItemType != kind || item.Quantity <= 0 ||
            !content.Consumables.TryGetValue(item.ItemId, out var ticket) || ticket.Type != kind ||
            (kind is 317 or 334 && ticket.Value != uniform.Rule.Grade + 1) ||
            !Promote(account, state, uniform, ticket.Value, now)) return null;
        return PromotionResult(account, uniform, [InventoryChanges.Consume(account, item, 1)], false);
    }

    private bool Promote(Account account, JsonArray state, OwnedUniform uniform, int grade, long now)
    {
        if (grade <= uniform.Rule.Grade || content.At(uniform.Rule.Group, grade) is not { } target ||
            Options(uniform) is not { } options) return false;
        if ((int?)uniform.Value["equipYN"] == 1)
        {
            var hero = CurrentHero(account, uniform.Rule.HeroGroup);
            if (hero is null) return false;
            var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            details["cosID"] = target.Item;
            hero.DetailsJson = details.ToJsonString();
        }
        var expanded = options.ToList();
        for (var n = uniform.Rule.Grade; n < grade; n++)
        {
            var link = content.At(uniform.Rule.Group, n)!.RequiredUniform;
            expanded.Add(OwnedGroup(state, link, now) is null ? "0-0-0" : Roll(content.At(uniform.Rule.Group, n + 1)!));
        }
        uniform.Value["cosGrade"] = grade; uniform.Value["cosID"] = target.Item; uniform.Value["cosExp"] = 0;
        uniform.Value["cosOpts"] = string.Join(',', expanded);
        return true;
    }

    private JsonObject? ChangeOption(Account account, JsonArray state, IReadOnlyDictionary<string, string> p, long now)
    {
        var uniform = Requested(state, p, now);
        if (uniform is null || !N(p, "cosOptNo", out var slot) || slot <= 0 || slot >= uniform.Rule.Grade ||
            Options(uniform) is not { } options ||
            OwnedGroup(state, content.At(uniform.Rule.Group, slot)!.RequiredUniform, now) is null) return null;
        var definition = content.At(uniform.Rule.Group, slot + 1)!;
        options[slot - 1] = Roll(definition);
        CurrencyChanges.Spend(account, "gcoin", definition.OptionCost);
        uniform.Value["cosOpts"] = string.Join(',', options);
        return new JsonObject { ["cos"] = uniform.Value.DeepClone(), ["ugi"] = CurrencyChanges.Project(account) };
    }

    private string Roll(UniformRule definition)
    {
        var sample = draw(0, 10000);
        foreach (var option in content.OptionPools[definition.OptionGroup])
        {
            sample -= option.Weight;
            if (sample < 0) return $"{definition.OptionGroup}-{option.Ability}-{draw(option.Min, option.Max + 1)}";
        }
        throw new InvalidDataException("Uniform option weight table does not cover the draw.");
    }

    private OutfitPlan? Outfit(Account account, int group, long? expected, int uniformGroup, int item)
    {
        var hero = CurrentHero(account, group);
        if (hero is null || (expected.HasValue && hero.CharacterId != expected) ||
            !heroes.Heroes.TryGetValue(hero.CharacterId, out var from)) return null;
        var candidates = variants.GetValueOrDefault((group, from.Tier, from.Grade, uniformGroup));
        var target = candidates?.Length == 1 ? candidates[0] : candidates?.SingleOrDefault(x => x.Visible);
        if (target is null) return null;
        var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
        if (details["skill"] is not JsonArray learned) return null;
        var newSkills = new JsonArray();
        for (var i = 0; i < learned.Count; i++)
        {
            if ((int?)learned[i] is not { } oldSkill) return null;
            var sourceIndex = i < 6 ? i : Enumerable.Range(6, Math.Max(0, from.Skills.Count - 6))
                .FirstOrDefault(n => from.Skills[n] > 0 && from.Skills[n] / 100 == oldSkill / 100, i);
            if (sourceIndex >= target.Skills.Count || target.Skills[sourceIndex] <= 0) return null;
            newSkills.Add(target.Skills[sourceIndex] / 100 * 100 + oldSkill % 100);
        }
        details["id"] = target.Id; details["cosID"] = item; details["skill"] = newSkills;
        return new OutfitPlan(hero, target, details);
    }

    private static JsonNode ApplyOutfit(Account account, JsonArray state, JsonObject? selected, OutfitPlan plan)
    {
        foreach (var row in state.OfType<JsonObject>().Where(x => (int?)x["gid"] == plan.Target.Group))
            row["equipYN"] = ReferenceEquals(row, selected) ? 1 : 0;
        if (plan.Hero.CharacterId == plan.Target.Id) plan.Hero.DetailsJson = plan.Details.ToJsonString();
        else HeroIdentityChanges.Replace(account, plan.Hero, new AccountCharacter
        {
            AccountId = account.Id, CharacterId = plan.Target.Id, Level = plan.Hero.Level,
            Experience = plan.Hero.Experience, DetailsJson = plan.Details.ToJsonString(),
        });
        var profile = JsonNode.Parse(account.Progress.Single(x => x.Name == "accountInfo").ValueJson)!;
        return profile["heroID"]?.DeepClone() ?? new JsonArray();
    }

    private OwnedUniform? Requested(JsonArray rows, IReadOnlyDictionary<string, string> p, long now) =>
        N(p, "heroGroupID", out var group) && N(p, "costumeID", out var item) ? Find(rows, group, item, now) : null;

    private OwnedUniform? Find(JsonArray rows, int group, int item, long now) =>
        rows.OfType<JsonObject>().Where(x => (int?)x["gid"] == group && (int?)x["cosID"] == item)
            .Select(x => Read(x, now)).SingleOrDefault(x => x is not null);

    private OwnedUniform? OwnedGroup(JsonArray rows, int group, long now) =>
        rows.OfType<JsonObject>().Select(x => Read(x, now)).FirstOrDefault(x => x?.Rule.Group == group);

    private OwnedUniform? Read(JsonObject row, long now)
    {
        if ((int?)row["cosID"] is not { } item || !byItem.TryGetValue(item, out var rule) ||
            (int?)row["cosGrade"] != rule.Grade || (int?)row["gid"] != rule.HeroGroup ||
            ((int?)row["cosGID"] is { } group && group != rule.Group) ||
            !IsPermanentOwned(row, now)) return null;
        return new(row, rule);
    }

    internal static bool IsPermanentOwned(JsonObject row, long now) =>
        !(row["isTrial"] is JsonValue trial && trial.TryGetValue<bool>(out var active) && active) &&
        row["trialYN"]?.ToString() is not ("1" or "Y") &&
        !((long?)row["expireTime"] is > 0 and var expiry && expiry <= now);

    private static string[]? Options(OwnedUniform owned)
    {
        var value = (string?)owned.Value["cosOpts"] ?? "";
        var parts = value.Length == 0 ? [] : value.Split(',');
        return parts.Length == owned.Rule.Grade - 1 ? parts : null;
    }

    private static JsonObject PromotionResult(Account account, OwnedUniform uniform, IEnumerable<InventoryAmount> changes, bool lockYn)
    {
        var value = uniform.Value.DeepClone().AsObject();
        value["item"] = ItemRows(changes, lockYn); value["ugi"] = CurrencyChanges.Project(account);
        return value;
    }

    private static AccountCharacter? CurrentHero(Account account, int group) =>
        account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == group);

    private static AccountItem? Stack(Account account, long serial) => account.Items.SingleOrDefault(x => x.InstanceId == serial);

    private static JsonArray ItemRows(IEnumerable<InventoryAmount> changes, bool lockYn) =>
        new(changes.Select(x =>
        {
            var row = new JsonObject { ["isn"] = x.InstanceId, ["qty"] = x.Quantity };
            if (lockYn) row["lockYN"] = x.LockYN;
            return (JsonNode)row;
        }).ToArray());

    private static JsonObject Reply(long now, JsonObject desc) => new() { ["err"] = 0, ["now"] = now, ["desc"] = desc };
    private static bool N(IReadOnlyDictionary<string, string> p, string name, out int value) => int.TryParse(p.GetValueOrDefault(name), out value);
    private static bool L(IReadOnlyDictionary<string, string> p, string name, out long value) => long.TryParse(p.GetValueOrDefault(name), out value);
    private sealed record OwnedUniform(JsonObject Value, UniformRule Rule);
    private sealed record OutfitPlan(AccountCharacter Hero, HigherHero Target, JsonObject Details);
}
