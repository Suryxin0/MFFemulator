using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record JarvisChip(int TeamBuffItemId, int Slot, int MaterialId);
public sealed record JarvisMaterials(int TeamBuffItemId, int[] MaterialIds, int[] MaterialQtys, long Gold);
public sealed record JarvisUpgrade(int TeamBuffItemId, int Upgrade, int[] MaterialIds, int[] MaterialQtys, long Gold);
public sealed record JarvisOptionGroups(int TeamBuffItemId, int UpgradeValue, int OptionGroup1, int OptionGroup2)
{
    internal IEnumerable<int> ActiveGroups => new[] { OptionGroup1, OptionGroup2 }.Where(x => x > 0);
}
public sealed record JarvisOption(int SkillId, int Type, int Prob);
public sealed record JarvisBreak(int Grade, int IsPremium, int ItemId, int ItemQty);

public sealed record JarvisContent(int SchemaVersion, string SourceVersion, string BundleSha256, string ProbabilityRevision,
    Dictionary<int, JarvisChip> Chips, Dictionary<int, JarvisUpgrade[]> Upgrades, Dictionary<int, JarvisMaterials> Reroll,
    Dictionary<int, JarvisOptionGroups[]> Changes, JarvisBreak[] Breaks, Dictionary<int, JarvisOption[]> Options)
{
    public static JarvisContent Load(string path, ItemIndexContent inventory)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<JarvisContent>(gzip, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("J.A.R.V.I.S. rules are empty.");
        var index = inventory.Items.ToDictionary(x => x.ItemId);
        if (data.SchemaVersion != 1 || data.SourceVersion != inventory.ClientVersion ||
            !string.Equals(data.BundleSha256, inventory.Source.BundleSha256, StringComparison.OrdinalIgnoreCase) ||
            !data.Chips.Keys.ToHashSet().SetEquals(index.Values.Where(x => x.ItemType is 15 or 16).Select(x => x.ItemId)) ||
            !data.Chips.Keys.ToHashSet().SetEquals(data.Upgrades.Keys) ||
            !data.Chips.Keys.ToHashSet().SetEquals(data.Reroll.Keys) ||
            !data.Chips.Keys.ToHashSet().SetEquals(data.Changes.Keys) ||
            data.Chips.Any(x => x.Key != x.Value.TeamBuffItemId || x.Value.Slot < 1 ||
                index.GetValueOrDefault(x.Value.MaterialId)?.ItemType is not (140 or 141)) ||
            data.Options.Values.Any(x => x.Length == 0 || x.Sum(r => r.Prob) != 10_000 ||
                x.Any(r => r.Type != 99999 || r.SkillId <= 0 || r.Prob < 0)) ||
            !data.Options.Keys.ToHashSet().SetEquals(data.Changes.Values.SelectMany(x => x).SelectMany(x => x.ActiveGroups)) ||
            data.Breaks.Any(x => x.ItemQty < 1 || !index.ContainsKey(x.ItemId)))
            throw new InvalidDataException("J.A.R.V.I.S. rules do not match the target item index.");
        return data;
    }

    public string RollOptions(int chipId, int level, Func<int, int> draw)
    {
        var groups = Changes[chipId].Single(x => x.UpgradeValue == level).ActiveGroups;
        return string.Join(',', groups.Select(group => Format(group, DrawSkill(group, draw))));
    }

    internal string UpgradeOptions(int chipId, int level, string current)
    {
        var previous = Changes[chipId].Single(x => x.UpgradeValue == level - 1).ActiveGroups.ToArray();
        var next = Changes[chipId].Single(x => x.UpgradeValue == level).ActiveGroups.ToArray();
        var skills = current.Split(',');
        if (previous.Length != next.Length || skills.Length != previous.Length)
            throw new InvalidDataException("Stored J.A.R.V.I.S. options do not match the upgrade ladder.");
        for (var i = 0; i < skills.Length; i++)
        {
            var tokens = skills[i].Split('-');
            if (tokens.Length != 3 || !int.TryParse(tokens[0], out var group) || group != previous[i] ||
                !int.TryParse(tokens[2], out var skill) || !Options[group].Any(x => x.SkillId == skill) ||
                !Options[next[i]].Any(x => x.SkillId == skill + 1))
                throw new InvalidDataException("Stored J.A.R.V.I.S. skill is missing from its upgrade group.");
            skills[i] = Format(next[i], skill + 1);
        }
        return string.Join(',', skills);
    }

    private static string Format(int group, int skill) => FormattableString.Invariant($"{group}-99999-{skill}");

    private int DrawSkill(int group, Func<int, int> draw)
    {
        var roll = draw(10_000);
        foreach (var option in Options[group])
        {
            roll -= option.Prob;
            if (roll < 0) return option.SkillId;
        }
        throw new InvalidDataException("J.A.R.V.I.S. draw is outside its verified group.");
    }
}
