using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record HigherGrowthResult(string Operation, long Now, JsonObject Hero,
    IReadOnlyList<InventoryAmount> Items, JsonObject Ugi, JsonObject Aro,
    bool? Success = null, long? RepresentativeHero = null);

// Reuses the old potential/tier/PHUseHeroMap planners, but reads 12.4.1 tables.
// Account persistence owns both mutation and replay. No synthetic game errors,
// fake search progress, fixed hero whitelist, or one-stack-only rule is added.
public sealed class HigherGrowthService(IHeroGrowthAccountStore accounts, HigherGrowthContent content,
    EquipmentContent equipment, HeroGrowthContent basic, Func<int, int, int>? random = null)
{
    private readonly Func<int, int, int> draw = random ?? RandomNumberGenerator.GetInt32;

    public Task<HigherGrowthResult?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> p, CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<HigherGrowthResult>(session, async (account, receipts, now, token) =>
        {
            if (!p.TryGetValue("heroGroupID", out var text) || !int.TryParse(text, out var group)) return null;
            var key = "higher:" + operation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(p.Where(x => x.Key != "uID").OrderBy(x => x.Key)))));
            if (await receipts.FindAsync(key, token) is { } old)
                return JsonSerializer.Deserialize<HigherGrowthResult>(old.ValueJson, JsonSerializerOptions.Web);
            var hero = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == group);
            if (hero is null || !content.Heroes.TryGetValue(hero.CharacterId, out var form)) return null;
            var value = HeroGrowthService.Snapshot(hero);
            var result = operation switch
            {
                "OpenHeroPotential" => Open(account, hero, value, form, now),
                "UpgradeHeroPotential" => Enhance(account, hero, value, form, p, now),
                "PHUseHeroMap" => Level(account, hero, value, form, p, now),
                "UpgradeHeroTier" => Tier(account, hero, value, form, p, now),
                _ => null
            };
            if (result is null) return null;
            receipts.Add(new HeroGrowthReceipt { RequestKey = key,
                ValueJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
            return result;
        }, cancellationToken);

    private HigherGrowthResult? Open(Account account, AccountCharacter hero, JsonObject value, HigherHero form, long now)
    {
        var pg = (int)value["pg"]!;
        if (pg != 0 && !content.PotentialLimits.Take(content.PotentialLimits.Count - 1).Contains(pg)) return null;
        if (!content.Potentials.TryGetValue($"{form.Group}:{pg + 1}", out var target)) return null;
        var ready = target.Band switch
        {
            1 => form.Tier >= C("REQ_POTENTIAL_SEARCH_TIER")
                && (int)value["grade"]! >= C("REQ_POTENTIAL_SEARCH_GRADE")
                && hero.Level >= C("REQ_POTENTIAL_SEARCH_LEVEL")
                && EquipmentReady(value, form.Group, C("REQ_POTENTIAL_SEARCH_GEAR")),
            2 => form.Tier >= 3 && (int)value["grade"]! >= C("REQ_POTENTIAL_SEARCH_GRADE")
                && hero.Level >= C("REQ_INFINITY_UPGRADE_LEVEL")
                && EquipmentReady(value, form.Group, C("REQ_INFINITY_UPGRADE_GEAR")),
            3 => form.Tier == 4 && hero.Level >= C("REQ_INFINITY_UPGRADE_LEVEL_TIER4"),
            _ => false
        };
        if (!ready || (int)value["psp"]! < target.SearchPoints) return null;
        value["pg"] = target.Grade;
        value["psp"] = 0;
        Save(hero, value);
        return Result(account, "potentialOpen", hero, [], now);
    }

    private HigherGrowthResult? Enhance(Account account, AccountCharacter hero, JsonObject value, HigherHero form,
        IReadOnlyDictionary<string, string> p, long now)
    {
        var pg = (int)value["pg"]!;
        if (!content.Potentials.TryGetValue($"{form.Group}:{pg}", out var current)
            || !content.Potentials.TryGetValue($"{form.Group}:{pg + 1}", out var target)
            || current.Band != target.Band || hero.Level < current.MaximumLevel) return null;
        var selected = Select(account, p);
        if (selected is null) return null;
        long points = (int)value["rpup"]!;
        foreach (var (item, quantity) in selected)
        {
            var material = current.Materials.SingleOrDefault(x => x.Id == item.ItemId && x.Type == item.ItemType);
            if (material is null) return null;
            points = checked(points + quantity * material.Points);
        }
        points = Math.Min(points, current.SuccessPoints);
        var coin = checked(current.CoinPerPercent * (points * 100 / current.SuccessPoints));
        var success = points == current.SuccessPoints || draw(0, current.SuccessPoints) < points;
        var items = selected.Select(x => InventoryChanges.Consume(account, x.Item, x.Quantity)).ToArray();
        account.Balances.Single(x => x.Resource == "gcoin").Amount -= coin;
        value["rpup"] = success ? 0 : (int)(points / 2);
        if (success)
        {
            value["pg"] = target.Grade;
            value["mLv"] = target.MaximumLevel;
        }
        Save(hero, value);
        return Result(account, "potentialEnhance", hero, items, now) with { Success = success };
    }

    private HigherGrowthResult? Level(Account account, AccountCharacter hero, JsonObject value, HigherHero form,
        IReadOnlyDictionary<string, string> p, long now)
    {
        if (!content.Potentials.TryGetValue($"{form.Group}:{(int)value["pg"]!}", out var potential)
            || hero.Level >= (int)value["mLv"]!) return null;
        var selected = Select(account, p);
        if (selected is null) return null;
        long added = 0;
        foreach (var (item, quantity) in selected)
        {
            long exp;
            if (item.ItemType == 100 && content.Fragments.TryGetValue(item.ItemId, out var fragment))
                exp = fragment == form.Group && potential.OwnFragmentExp > 0
                    ? potential.OwnFragmentExp : potential.FragmentExp;
            else if (!content.LevelMaterials.TryGetValue($"{potential.Band}:{form.GrowType}:{item.ItemId}", out exp)) return null;
            if (exp <= 0) return null;
            added = checked(added + exp * quantity);
        }
        var level = hero.Level;
        var experience = checked(hero.Experience + added);
        var cap = (int)value["mLv"]!;
        while (level < cap)
        {
            if (!content.Thresholds.TryGetValue($"{form.Status}:{form.Grade}:{level}", out var threshold)
                || threshold <= 0) return null;
            if (experience < threshold) break;
            experience -= threshold;
            level++;
        }
        if (level == cap) experience = 0; // Existing planner's capped-EXP convention; no spill into next potential band.
        var items = selected.Select(x => InventoryChanges.Consume(account, x.Item, x.Quantity)).ToArray();
        hero.Level = level;
        hero.Experience = experience;
        return Result(account, "potentialLevel", hero, items, now);
    }

    private HigherGrowthResult? Tier(Account account, AccountCharacter hero, JsonObject value, HigherHero form,
        IReadOnlyDictionary<string, string> p, long now)
    {
        // Current T4 has a separate discount system. Do not silently charge the
        // legacy full-price row before that contract has been reconciled.
        if (form.Tier is not (1 or 2) || !content.Heroes.TryGetValue(form.Next, out var target)
            || !content.Tiers.TryGetValue($"{form.Group}:{form.Tier}", out var rule)
            || target.Tier != form.Tier + 1 || !target.Visible || !form.Visible
            || form.Grade != 6 || (int)value["grade"]! != 6 || (int)value["aLv"]! < 6
            || hero.Level < (int)value["mLv"]!) return null;
        var rank = form.Tier == 1 ? C("REQ_POTENTIAL_SEARCH_GEAR") : C("REQ_INFINITY_UPGRADE_GEAR");
        if (!EquipmentReady(value, form.Group, rank)
            || (form.Tier == 2 && ((int)value["pg"]! < content.PotentialLimits[0] || form.PotentialAwaken != 0))) return null;
        if (!p.TryGetValue("isn", out var encoded)) return null;
        var serials = Encoding.ASCII.GetString(Convert.FromBase64String(encoded)).Split(',').Select(long.Parse).Distinct().ToArray();
        var selected = new List<(AccountItem Item, long Quantity)>();
        foreach (var material in rule.Materials)
        {
            var remaining = material.Quantity;
            foreach (var serial in serials)
            {
                var item = account.Items.SingleOrDefault(x => x.InstanceId == serial
                    && x.ItemId == material.Id && x.ItemType == material.Type);
                if (item is null) continue;
                var used = Math.Min(remaining, item.Quantity);
                if (used > 0) selected.Add((item, used));
                remaining -= used;
                if (remaining == 0) break;
            }
            if (remaining != 0) return null;
        }
        var changes = selected.Select(x => InventoryChanges.Consume(account, x.Item, x.Quantity)).ToArray();
        account.Balances.Single(x => x.Resource == "gcoin").Amount -= rule.Coin;
        var skills = value["skill"]!.AsArray();
        // Skills change base with tier/uniform, while learned levels survive.
        value["skill"] = new JsonArray(skills.Select((x, i) => (JsonNode)JsonValue.Create(
            target.Skills[i] - target.Skills[i] % 100 + (int)x! % 100)!).ToArray());
        var oldId = hero.CharacterId;
        var replacement = new AccountCharacter { AccountId = account.Id, CharacterId = target.Id,
            Level = hero.Level, Experience = hero.Experience, DetailsJson = hero.DetailsJson };
        Save(replacement, value);
        account.Characters.Remove(hero);
        account.Characters.Add(replacement);
        var fragment = account.Progress.Single(x => x.Name == "accountInfo");
        var profile = JsonNode.Parse(fragment.ValueJson)!.AsObject();
        if (profile["heroID"] is JsonArray deck)
            for (var i = 0; i < deck.Count; i++) if ((long?)deck[i] == oldId) deck[i] = target.Id;
        long? representative = null;
        if ((long?)profile["repHeroId"] == oldId) profile["repHeroId"] = representative = target.Id;
        fragment.ValueJson = profile.ToJsonString();
        AddAgentGrowth(account, form.Tier, target.Tier);
        return Result(account, "tier", replacement, changes, now) with { RepresentativeHero = representative };
    }

    private static List<(AccountItem Item, long Quantity)>? Select(Account account, IReadOnlyDictionary<string, string> p)
    {
        if (!p.TryGetValue("data", out var encoded) || !p.TryGetValue("cnt", out var countText)
            || !long.TryParse(countText, out var count)) return null;
        var entries = Encoding.ASCII.GetString(Convert.FromBase64String(encoded)).Split(',')
            .Select(x => x.Split('-').Select(long.Parse).ToArray()).ToArray();
        if (entries.Any(x => x.Length != 2 || x[1] <= 0) || entries.Sum(x => x[1]) != count) return null;
        var selected = new List<(AccountItem, long)>();
        foreach (var group in entries.GroupBy(x => x[0]))
        {
            var quantity = group.Sum(x => x[1]);
            var item = account.Items.SingleOrDefault(x => x.InstanceId == group.Key && x.Quantity >= quantity);
            if (item is null) return null;
            selected.Add((item, quantity));
        }
        return selected;
    }

    private bool EquipmentReady(JsonObject value, int group, int rank)
    {
        var gear = value["equipments"]!.AsArray().Select(x => x!.AsObject()).ToArray();
        return Enumerable.Range(1, 4).All(slot => gear.Any(x => (int)x["type"]! == slot
            && equipment.Equipment.TryGetValue((int)x["id"]!, out var row)
            && row.Group == group && row.Slot == slot && row.Rank >= rank));
    }

    private int C(string name) => content.Constants[name];
    private static void Save(AccountCharacter hero, JsonObject value)
    {
        var details = value.DeepClone().AsObject();
        foreach (var name in new[] { "id", "lv", "exp" }) details.Remove(name);
        hero.DetailsJson = details.ToJsonString();
    }

    private void AddAgentGrowth(Account account, int from, int to)
    {
        var fragment = account.Progress.Single(x => x.Name == "aro");
        var agent = JsonNode.Parse(fragment.ValueJson)!.AsObject();
        var exp = (long)agent["agge"]! + basic.AgentGrowth[$"{to}:6"] - basic.AgentGrowth[$"{from}:6"];
        var level = basic.AgentLevels.OrderBy(x => x.Level).FirstOrDefault(x => exp < x.MaximumExp)?.Level
            ?? basic.AgentLevels.Max(x => x.Level);
        agent["agsp"] = (long)agent["agsp"]! + level - (int)agent["aggl"]!;
        agent["agge"] = exp; agent["aggl"] = level; agent["aglv"] = level + (int)agent["agel"]!;
        fragment.ValueJson = agent.ToJsonString();
    }

    private static HigherGrowthResult Result(Account account, string operation, AccountCharacter hero,
        IReadOnlyList<InventoryAmount> items, long now)
    {
        var ugi = JsonNode.Parse(account.Progress.Single(x => x.Name == "ugi").ValueJson)!.AsObject();
        foreach (var balance in account.Balances) ugi[balance.Resource] = balance.Amount;
        var aro = JsonNode.Parse(account.Progress.Single(x => x.Name == "aro").ValueJson)!.AsObject();
        return new(operation, now, HeroGrowthService.Snapshot(hero), items, ugi, aro);
    }
}
