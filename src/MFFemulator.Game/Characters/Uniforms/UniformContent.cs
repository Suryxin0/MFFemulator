using System.Text.Json;
using System.Text.Json.Nodes;

namespace MFFemulator.Game.Characters;

public sealed record UniformRule(int Group, int Grade, int HeroGroup, int Item, long Exp, long Coin,
    int RequiredUniform, IReadOnlyList<UniformMaterial> Materials, int OptionGroup, long OptionCost);
public sealed record UniformMaterial(int Id, long Count);
public sealed record UniformOption(int Id, int Ability, int Min, int Max, int Weight);
public sealed record UniformConsumable(int Type, int Value);

public sealed record UniformContent(string SourceVersion, string BundleSha256, IReadOnlyDictionary<int, UniformRule> Upgrades,
    IReadOnlyDictionary<int, IReadOnlyList<UniformOption>> OptionPools,
    IReadOnlyDictionary<int, UniformConsumable> Consumables,
    IReadOnlyDictionary<int, int> Synergy, int SynergyDiscount, int UniformToken)
{
    public static UniformContent Load(string path, HigherGrowthContent heroes)
    {
        var result = JsonSerializer.Deserialize<UniformContent>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing uniform content.");
        if (result.SourceVersion != heroes.SourceVersion || result.BundleSha256 != heroes.BundleSha256 ||
            result.Upgrades.Count == 0 || result.Upgrades.Any(p => p.Key != Key(p.Value.Group, p.Value.Grade)) ||
            result.Synergy is null || result.SynergyDiscount is < 0 or > 10000 || result.UniformToken <= 0 ||
            result.Synergy.Any(pair => result.At(pair.Key, 1) is null || result.Synergy.GetValueOrDefault(pair.Value) != pair.Key) ||
            result.OptionPools.Values.Any(pool => pool.Count == 0 || pool.Sum(x => x.Weight) != 10000 ||
                pool.Any(x => x.Min < 0 || x.Min > x.Max || x.Weight <= 0)))
            throw new InvalidDataException("Uniform rules do not match the current hero content.");
        return result;
    }

    private static int Key(int group, int grade) => checked(group * 10 + grade);
    public UniformRule? At(int group, int grade) => group is > 0 and < int.MaxValue / 10 && grade is >= 1 and <= 6
        ? Upgrades.GetValueOrDefault(Key(group, grade)) : null;
}

public sealed record UniformOffer(int Id, int Group, int PriceType, int PriceItem, long Price, long SalePrice, long FirstPrice,
    long Starts, long Ends, long SaleStarts, long SaleEnds, JsonObject Row)
{
    public bool IsOpen(long now) => Starts <= now && (Ends == 0 || now < Ends);
    public (long Amount, bool First) Quote(long now, bool eligible, int synergyDiscount = 0)
    {
        var first = eligible && FirstPrice > 0;
        var amount = first ? FirstPrice : SalePrice > 0 && SaleStarts < now && now < SaleEnds ? SalePrice : Price;
        return (checked(amount * (10000 - synergyDiscount)) / 10000, first);
    }
}

public sealed class UniformShopContent
{
    public string ShopVersion { get; }
    public string SourceSha256 { get; }
    public IReadOnlyDictionary<int, UniformOffer> Goods { get; }

    public UniformShopContent(string shopVersion, IReadOnlyDictionary<int, UniformOffer> goods, string sourceSha256 = "")
    {
        ShopVersion = shopVersion; Goods = goods; SourceSha256 = sourceSha256;
    }

    public static UniformShopContent Load(string path, UniformContent uniforms)
    {
        var source = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var version = (string?)source["shopVersion"];
        var digest = (string?)source["sourceSha256"];
        if ((string?)source["sourceVersion"] != uniforms.SourceVersion || string.IsNullOrEmpty(version) ||
            !version.All(char.IsAsciiDigit) || digest?.Length != 64)
            throw new InvalidDataException("Uniform shop content version mismatch.");
        var result = new Dictionary<int, UniformOffer>();
        foreach (var (key, raw) in source["goods"]!.AsObject())
        {
            var row = raw!.DeepClone().AsObject();
            int I(string field) => (int?)row[field] ?? 0;
            long L(string field) => (long?)row[field] ?? 0;
            if (I("id").ToString(System.Globalization.CultureInfo.InvariantCulture) != key ||
                I("gT") != 700 || I("gQ") != 1 || I("cate") != 7)
                throw new InvalidDataException("Inconsistent uniform offer identity.");
            var priceType = I("pT");
            var grade = uniforms.At(I("gV"), 1);
            // These rows are the versioned uniform slice, not a generic cash
            // shop. Leave conditioned/bundled rewards to their own transaction.
            if (grade is null || (bool?)row["vis"] != true || priceType is not (1 or 2 or 100) ||
                L("price") < 0 || L("pS") < 0 || L("fpp") < 0 ||
                (priceType == 100) != (I("pID") > 0) ||
                new[] { "lbc", "dbq", "rVG", "requestId", "bT", "fB" }.Any(x => Flag(row[x])))
                continue;
            row.Remove("hasGrowthRules");
            result.Add(I("id"), new UniformOffer(I("id"), I("gV"), priceType, I("pID"), L("price"), L("pS"),
                L("fpp"), L("st"), L("et"), L("sst"), L("set"), row));
        }
        if (result.Count == 0) throw new InvalidDataException("No applicable uniform offers.");
        return new UniformShopContent(version, result, digest);
    }

    private static bool Flag(JsonNode? node) => node is JsonValue value &&
        (value.TryGetValue<bool>(out var boolean) ? boolean : value.TryGetValue<int>(out var number) && number != 0);
}
