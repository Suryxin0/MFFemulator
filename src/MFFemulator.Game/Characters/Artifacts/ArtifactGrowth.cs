using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed partial class ArtifactService
{
    private ArtifactState? ResolveTarget(Account account, IReadOnlyDictionary<string, string> p)
    {
        if (!L(p, "sourceISN", out var serial)) return null;
        if (serial > 0)
        {
            var item = FindArtifact(account, serial);
            return item is null ? null : new ArtifactState(item, null, JsonNode.Parse(item.DetailsJson)!.AsObject(), item.ItemId);
        }
        var hero = ResolveHero(account, p);
        var equip = hero is null ? null : Equipped(hero);
        return equip is not null && (int?)equip["id"] is { } id && content.Items.ContainsKey(id)
            ? new ArtifactState(null, hero, equip, id) : null;
    }

    private JsonObject? EnhanceArtifact(Account account, IReadOnlyDictionary<string, string> p)
    {
        var target = ResolveTarget(account, p);
        if (target is null || !L(p, "mISN", out var materialSerial) || !N(p, "mCount", out var count) || count <= 0 ||
            account.Items.SingleOrDefault(x => x.InstanceId == materialSerial && x.ItemId == content.DustItemId &&
                x.ItemType == 129 && x.Quantity >= count) is not { } material ||
            !content.Enchant.TryGetValue(target.Level, out var rule) || target.Level >= content.MaxLevel) return null;
        var points = (int)Math.Min(rule.Maximum, checked((long)target.Progress + (long)count * rule.MaterialPoint));
        var cost = checked(((points + 9_999L) / 10_000) * rule.Coin);
        var success = Roll(ArtifactContent.ProbabilityScale) < points;
        var level = target.Level + (success ? 1 : 0);
        var option = OptionsAtLevel(target.Id, target.Value, level);
        CurrencyChanges.Spend(account, "gcoin", cost);
        target.Value["enLv"] = level;
        target.Value[target.ProgressKey] = success ? 0 : checked((int)((long)points * content.FailureProgress / ArtifactContent.FailureProgressScale));
        target.Value["opt"] = option;
        InventoryChanges.Consume(account, material, count);
        target.Save();
        var updates = new JsonArray(ProjectItem(material));
        if (target.Item is not null) updates.Add(ProjectItem(target.Item));
        var result = new JsonObject { ["updateItemList"] = updates, ["isSuccess"] = success ? 1 : 0,
            ["coin"] = account.Balances.Single(x => x.Resource == "gcoin").Amount };
        if (target.Hero is not null) result["equip"] = target.Value.DeepClone();
        return result;
    }

    private JsonObject? RerollArtifact(Account account, IReadOnlyDictionary<string, string> p)
    {
        var target = ResolveTarget(account, p);
        if (target is null || !content.Convert.TryGetValue(content.Items[target.Id].Grade, out var rule) ||
            !L(p, "materialISN", out var serial) || serial == target.Item?.InstanceId ||
            account.Items.SingleOrDefault(x => x.InstanceId == serial && x.Quantity > 0) is not { } material) return null;
        var sameGrade = FindArtifact(account, serial) is { } artifact &&
            content.Items[artifact.ItemId].Grade == content.Items[target.Id].Grade;
        if (!sameGrade && (material.ItemType != 137 || material.ItemId != rule.ItemId)) return null;
        var old = ((string?)target.Value["opt"] ?? "").Split(',');
        var privateEntry = old.Length >= 3 ? old[2] : null;
        var option = GenerateOptions(target.Id, target.Level, privateEntry);
        CurrencyChanges.Spend(account, "gcoin", content.Break[content.Items[target.Id].Grade].ChangeCoin);
        target.Value["opt"] = option;
        InventoryChanges.Consume(account, material, 1);
        target.Save();
        var updates = new JsonArray();
        if (target.Item is not null) updates.Add(ProjectItem(target.Item));
        updates.Add(ProjectItem(material));
        var result = new JsonObject { ["updateItemList"] = updates,
            ["coin"] = account.Balances.Single(x => x.Resource == "gcoin").Amount };
        if (target.Hero is not null) result["equip"] = target.Value.DeepClone();
        return result;
    }

    // Reused by the isolated fixture. Production operations only materialize
    // an empty legacy option string when the owning artifact is actually used.
    public string GenerateOptions(int itemId, int level = 0, string? privateEntry = null)
    {
        var definition = content.Items[itemId];
        var ability = Choose(weights.Primary.ToArray(), x => x.Value, ArtifactContent.ProbabilityScale).Key;
        var primary = definition.Primary[ability];
        var publicOption = Choose(content.OptionGroups[primary.PublicGroup], x => x.Weight, ArtifactContent.OptionScale);
        var result = $"0-{ability}-{content.GradeLevels[definition.Grade][level]},{primary.PublicGroup}-{publicOption.Type}-{publicOption.SkillId}";
        if (primary.PrivateGroup != 0)
        {
            if (privateEntry is null)
            {
                var chosen = Choose(content.OptionGroups[primary.PrivateGroup], x => x.Weight, ArtifactContent.OptionScale);
                privateEntry = $"{primary.PrivateGroup}-{chosen.Type}-{chosen.SkillId}";
            }
            result += "," + privateEntry;
        }
        return result;
    }

    private string OptionsAtLevel(int id, JsonObject details, int level, bool preservePrimary = false)
    {
        var option = (string?)details["opt"] ?? "";
        if (option.Length == 0) return GenerateOptions(id, level);
        var entries = option.Split(',');
        var primary = entries[0].Split('-');
        if (primary.Length != 3 || primary[0] != "0" ||
            !int.TryParse(primary[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ability) ||
            !content.Items[id].Primary.ContainsKey(ability))
            throw new InvalidDataException("Saved artifact has an unrecognized primary option.");
        if (preservePrimary) return option;
        entries[0] = $"0-{ability}-{content.GradeLevels[content.Items[id].Grade][level]}";
        return string.Join(',', entries);
    }

    private int Roll(int limit)
    {
        var result = draw(limit);
        if (result < 0 || result >= limit) throw new InvalidOperationException("Artifact random source returned an out-of-range value.");
        return result;
    }

    private T Choose<T>(IReadOnlyList<T> candidates, Func<T, int> weight, int scale)
    {
        var remaining = Roll(scale);
        foreach (var candidate in candidates)
            if ((remaining -= weight(candidate)) < 0) return candidate;
        throw new InvalidDataException("Artifact probability table is incomplete.");
    }

    private sealed record ArtifactState(AccountItem? Item, HeroState? Hero, JsonObject Value, int Id)
    {
        public int Level => (int?)Value["enLv"] ?? 0;
        public string ProgressKey => Item is null ? "ep" : "enPt";
        public int Progress => (int?)Value[ProgressKey] ?? 0;
        public void Save()
        {
            if (Item is not null) Item.DetailsJson = Value.ToJsonString();
            else Hero!.Save();
        }
    }
}
