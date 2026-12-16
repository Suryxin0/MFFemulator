using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record HeroGrowthResult(string Operation, long Now, JsonObject Hero,
    IReadOnlyList<InventoryAmount> Items, JsonObject Ugi, JsonObject Aro,
    long MapIsn = 0, long MapQuantity = 0, long MaterialIsn = 0, long MaterialQuantity = 0);

// Migrated from the old summon, rank/mastery and EXP-chip planners. The
// account store owns the transaction; wire fields are projected by Server.
public sealed class HeroGrowthService(IHeroGrowthAccountStore accounts, HeroGrowthContent content)
{
    public Task<HeroGrowthResult?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<HeroGrowthResult>(session, async (account, receipts, now, token) =>
        {
            var p = parameters;
            var chip = operation == "UseItem" && p.GetValueOrDefault("itemType") == "302"
                       && p.GetValueOrDefault("type") == "1";
            var selections = chip && p.TryGetValue("data", out var data)
                ? Encoding.ASCII.GetString(Convert.FromBase64String(data)).Split(',')
                    .Select(x => x.Split('-').Select(long.Parse).ToArray()).ToArray() : [];
            var group = chip && selections.Length > 0 ? (int)selections[0][0]
                : p.TryGetValue("heroGroupID", out var text) && int.TryParse(text, out var parsed) ? parsed : 0;
            if (group == 0) return null;
            var identity = operation switch
            {
                "UseItem" when chip => "chip:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    JsonSerializer.Serialize(p.Where(x => x.Key != "uID").OrderBy(x => x.Key))))),
                "UseItem" when p.GetValueOrDefault("itemType") == "100" => $"summon:{group}",
                "EvolveHeroMulti" => $"rank:{group}:{p.GetValueOrDefault("targetGrade")}",
                "AwakenHeroMulti" => $"mastery:{group}:{p.GetValueOrDefault("targetAwakeLv")}",
                _ => null
            };
            if (identity is null) return null;
            if (await receipts.FindAsync(identity, token) is { } previous)
                return JsonSerializer.Deserialize<HeroGrowthResult>(previous.ValueJson, JsonSerializerOptions.Web);
            HeroGrowthResult? result;
            if (operation == "UseItem" && !chip) result = Summon(account, group, p, now);
            else
            {
                var hero = account.Characters.SingleOrDefault(x => (int)JsonNode.Parse(x.DetailsJson)!["gid"]! == group);
                if (hero is null) return null;
                result = chip ? UseChips(account, hero, selections, now)
                    : operation == "EvolveHeroMulti" ? Rank(account, hero, p, now)
                    : Mastery(account, hero, p, now);
            }
            if (result is null) return null;
            receipts.Add(new HeroGrowthReceipt { RequestKey = identity,
                ValueJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
            return result;
        }, cancellationToken);

    private HeroGrowthResult? Summon(Account account, int group, IReadOnlyDictionary<string, string> p, long now)
    {
        if (!content.Summons.TryGetValue(group, out var rule) || !p.TryGetValue("isn", out var serial)
            || !long.TryParse(serial, out var isn)) return null;
        var material = Material(account, isn, rule.MaterialId, rule.MaterialType, rule.Quantity);
        if (material is null || account.Characters.Any(x => (int)JsonNode.Parse(x.DetailsJson)!["gid"]! == group)) return null;
        var changed = InventoryChanges.Consume(account, material, rule.Quantity);
        var hero = Character(account.Id, rule.Hero);
        account.Characters.Add(hero);
        return Result(account, "summon", hero, [changed], now);
    }

    private HeroGrowthResult? UseChips(Account account, AccountCharacter hero, long[][] selected, long now)
    {
        if (!content.Ranks.ContainsKey(hero.CharacterId)) return null;
        var group = (int)JsonNode.Parse(hero.DetailsJson)!["gid"]!;
        var items = new List<(AccountItem Item, long Quantity)>();
        long added = 0;
        foreach (var entry in selected)
        {
            if (entry.Length != 3 || entry[0] != group || entry[2] <= 0) return null;
            var item = account.Items.SingleOrDefault(x => x.InstanceId == entry[1] && x.ItemType == 302);
            if (item is null || item.Quantity < entry[2] || !content.Chips.TryGetValue(item.ItemId, out var exp)) return null;
            items.Add((item, entry[2]));
            added = checked(added + exp * entry[2]);
        }
        foreach (var batch in items.GroupBy(x => x.Item))
            if (batch.Sum(x => x.Quantity) > batch.Key.Quantity) return null;
        var changes = items.GroupBy(x => x.Item).Select(x => InventoryChanges.Consume(account, x.Key, x.Sum(y => y.Quantity))).ToArray();
        HeroExperience.Add(hero, added, content);
        return Result(account, "chip", hero, changes, now);
    }

    private HeroGrowthResult? Rank(Account account, AccountCharacter hero, IReadOnlyDictionary<string, string> p, long now)
    {
        if (!content.Ranks.TryGetValue(hero.CharacterId, out var current)
            || !p.TryGetValue("targetGrade", out var gradeText) || !int.TryParse(gradeText, out var grade)
            || !p.TryGetValue("materialISNList", out var encoded) || grade <= current.Grade) return null;
        var steps = content.Ranks.Values.Where(x => x.HeroGroupId == current.HeroGroupId && x.Tier == current.Tier
            && x.UniformId == current.UniformId && x.Grade > current.Grade && x.Grade <= grade).OrderBy(x => x.Grade).ToArray();
        if (steps.Length != grade - current.Grade) return null;
        var target = steps[^1];
        var quantity = steps.Sum(x => (long)x.MapQuantity);
        var serials = Encoding.ASCII.GetString(Convert.FromBase64String(encoded)).Split(',').Select(long.Parse).Distinct().ToArray();
        var materials = serials.Select(isn => account.Items.SingleOrDefault(x => x.InstanceId == isn
            && x.ItemId == target.MapId && x.ItemType == 100)).ToArray();
        if (materials.Any(x => x is null) || materials.Sum(x => x!.Quantity) < quantity) return null;
        var changes = new List<InventoryAmount>();
        foreach (var material in materials)
        {
            if (quantity == 0) break;
            var amount = Math.Min(quantity, material!.Quantity);
            changes.Add(InventoryChanges.Consume(account, material, amount));
            quantity -= amount;
        }
        var value = Snapshot(hero);
        var learned = value["skill"]!.AsArray().ToDictionary(x => (int)x! / 100, x => (int)x!);
        value["id"] = target.HeroId;
        value["grade"] = target.Grade;
        value["mLv"] = target.MaximumLevel;
        value["skill"] = new JsonArray(target.SkillIds.Select(x => (JsonNode)JsonValue.Create(learned.GetValueOrDefault(x / 100, x))!).ToArray());
        var replacement = Character(account.Id, value);
        account.Characters.Remove(hero);
        account.Characters.Add(replacement);
        var profileFragment = account.Progress.Single(x => x.Name == "accountInfo");
        var profile = JsonNode.Parse(profileFragment.ValueJson)!.AsObject();
        if (profile["heroID"] is JsonArray deck)
            for (var index = 0; index < deck.Count; index++)
                if ((long?)deck[index] == hero.CharacterId) deck[index] = target.HeroId;
        profileFragment.ValueJson = profile.ToJsonString();
        account.Balances.Single(x => x.Resource == "gcoin").Amount -= steps.Sum(x => x.CoinCost);
        var agent = Agent(account);
        var delta = content.AgentGrowth[$"{target.Tier}:{target.Grade}"] - content.AgentGrowth[$"{current.Tier}:{current.Grade}"];
        var exp = (long)agent["agge"]! + delta;
        var level = content.AgentLevels.OrderBy(x => x.Level).FirstOrDefault(x => exp < x.MaximumExp)?.Level
            ?? content.AgentLevels.Max(x => x.Level);
        agent["agsp"] = (long)agent["agsp"]! + level - (int)agent["aggl"]!;
        agent["agge"] = exp;
        agent["aggl"] = level;
        agent["aglv"] = level + (int)agent["agel"]!;
        account.Progress.Single(x => x.Name == "aro").ValueJson = agent.ToJsonString();
        return Result(account, "rank", replacement, changes, now);
    }

    private HeroGrowthResult? Mastery(Account account, AccountCharacter hero, IReadOnlyDictionary<string, string> p, long now)
    {
        if (!p.TryGetValue("targetAwakeLv", out var text) || !int.TryParse(text, out var target)
            || !p.TryGetValue("artefactISN", out var artefact) || !long.TryParse(artefact, out var materialIsn)
            || !p.TryGetValue("heroMapISN", out var map) || !long.TryParse(map, out var mapIsn)) return null;
        var value = Snapshot(hero);
        var group = (int)value["gid"]!;
        var current = (int)value["aLv"]!;
        if (target <= current) return null;
        var steps = new List<HeroMasteryRule>();
        for (var i = current + 1; i <= target; i++)
        {
            if (!content.Masteries.TryGetValue($"{group}:{i}", out var step)) return null;
            steps.Add(step);
        }
        var rule = steps[0];
        var mapQuantity = steps.Sum(x => (long)x.MapQuantity);
        var materialQuantity = steps.Sum(x => (long)x.MaterialQuantity);
        var material = Material(account, materialIsn, rule.MaterialId, rule.MaterialType, materialQuantity);
        var mapItem = mapIsn == 0 ? null : Material(account, mapIsn, rule.MapId, 100, mapQuantity);
        if (material is null || (mapQuantity > 0 && mapItem is null)) return null;
        var changes = new List<InventoryAmount>();
        if (mapQuantity > 0) changes.Add(InventoryChanges.Consume(account, mapItem!, mapQuantity));
        var consumed = InventoryChanges.Consume(account, material, materialQuantity);
        changes.Add(consumed);
        value["aLv"] = target;
        hero.DetailsJson = Details(value);
        account.Balances.Single(x => x.Resource == "gcoin").Amount -= steps.Sum(x => x.CoinCost);
        return Result(account, "mastery", hero, changes, now) with
        { MapIsn = mapIsn, MapQuantity = mapItem?.Quantity ?? 0, MaterialIsn = materialIsn, MaterialQuantity = consumed.Quantity };
    }

    private static AccountItem? Material(Account account, long isn, int itemId, int itemType, long quantity) =>
        account.Items.SingleOrDefault(x => x.InstanceId == isn && x.ItemId == itemId && x.ItemType == itemType && x.Quantity >= quantity);

    private HeroGrowthResult Result(Account account, string operation, AccountCharacter hero, IReadOnlyList<InventoryAmount> changes, long now)
    {
        var ugi = JsonNode.Parse(account.Progress.Single(x => x.Name == "ugi").ValueJson)!.AsObject();
        foreach (var balance in account.Balances) ugi[balance.Resource] = balance.Amount;
        return new HeroGrowthResult(operation, now, Snapshot(hero), changes, ugi, Agent(account));
    }

    private JsonObject Agent(Account account)
    {
        var fragment = account.Progress.SingleOrDefault(x => x.Name == "aro");
        if (fragment is null)
        {
            fragment = new AccountProgress { AccountId = account.Id, Name = "aro", ValueJson = content.AgentTemplate.ToJsonString() };
            account.Progress.Add(fragment);
        }
        return JsonNode.Parse(fragment.ValueJson)!.AsObject();
    }

    public static JsonObject Snapshot(AccountCharacter hero)
    {
        var value = JsonNode.Parse(hero.DetailsJson)!.AsObject();
        value["id"] = hero.CharacterId;
        value["lv"] = hero.Level;
        value["exp"] = hero.Experience;
        return value;
    }

    private static AccountCharacter Character(long accountId, JsonObject value) => new()
    {
        AccountId = accountId, CharacterId = (long)value["id"]!, Level = (int)value["lv"]!,
        Experience = (long)value["exp"]!, DetailsJson = Details(value)
    };

    private static string Details(JsonObject value)
    {
        var details = value.DeepClone().AsObject();
        foreach (var key in new[] { "id", "lv", "exp" }) details.Remove(key);
        return details.ToJsonString();
    }
}
