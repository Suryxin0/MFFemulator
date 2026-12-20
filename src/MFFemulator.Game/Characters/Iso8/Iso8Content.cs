using System.Globalization;
using System.Text.Json.Nodes;

namespace MFFemulator.Game.Characters;

/// <summary>Versioned ISO-8 tables extracted from the 12.4.1 text bundle.</summary>
public sealed class Iso8Content
{
    public sealed record OptionWeight(int Id, int Ability, int Minimum, int Maximum, int Weight);
    public sealed record SetWeight(int SetId, int Weight);

    private readonly JsonObject data;
    public string? SourceVersion => (string?)data["source"]?["client_version"];
    public string? BundleSha256 => (string?)data["source"]?["bundle_sha256"];
    private Iso8Content(JsonObject data)
    {
        if ((string?)data["source"]?["client_version"] != "12.4.1")
            throw new InvalidDataException("Unexpected ISO-8 content version.");
        this.data = data;
    }

    public static Iso8Content Load(string path) => new(
        JsonNode.Parse(File.ReadAllText(path))?.AsObject()
        ?? throw new InvalidDataException("ISO-8 content is empty."));

    public Iso8Content ConfigureProbabilities(Func<int, OptionWeight[], int[]> optionWeights,
        Func<int, SetWeight[], int[]> setWeights, Func<int, int, int, int, int> criticalChance)
    {
        var copy = data.DeepClone().AsObject();
        foreach (var group in copy["random_options"]!.AsObject())
        {
            var rows = group.Value!.AsArray();
            var weights = optionWeights(int.Parse(group.Key, CultureInfo.InvariantCulture), rows.Select(row =>
                new OptionWeight((int)row!["id"]!, (int)row["ability_id"]!, (int)row["minimum"]!,
                    (int)row["maximum"]!, (int)row["weight"]!)).ToArray());
            for (var index = 0; index < rows.Count; index++) rows[index]!["weight"] = weights[index];
        }
        foreach (var group in copy["set_changes"]!.AsObject())
        {
            var rows = group.Value!.AsArray();
            var weights = setWeights(int.Parse(group.Key, CultureInfo.InvariantCulture), rows.Select(row =>
                new SetWeight((int)row!["set_id"]!, (int)row["weight"]!)).ToArray());
            for (var index = 0; index < rows.Count; index++) rows[index]!["weight"] = weights[index];
        }
        var scale = (int)copy["rules"]!["probability_scale"]!;
        foreach (var row in copy["enchant_levels"]!.AsArray().OfType<JsonObject>())
            row["x2Prob"] = criticalChance((int)row["grade"]!, (int)row["enchantLevel"]!, (int)row["x2Prob"]!, scale);
        return new(copy);
    }

    internal JsonObject? Item(int id) => data["items"]![id.ToString()]?.AsObject();
    internal JsonObject? Set(int id) => data["sets"]![id.ToString()]?.AsObject();
    internal JsonArray? SetChanges(int id) => data["set_changes"]![id.ToString()]?.AsArray();
    internal IReadOnlyList<int> RemovalPrices => data["rules"]!["remove_prices"]!.AsArray().Select(x => (int)x!).ToArray();
    internal IReadOnlyList<int> DeckPrices => data["rules"]!["unlock_deck_prices"]!.AsArray().Select(x => (int)x!).ToArray();
    internal JsonObject Rules => data["rules"]!.AsObject();
    internal JsonObject? Mix(int type, int grade) => data["mix"]![$"{type}:{grade}"]?.AsObject();
    internal JsonObject? Conversion(int type, int grade) => data["convert"]![$"{type}:{grade}"]?.AsObject();
    internal JsonObject? Stone(int type, int grade) => data["items"]!.AsObject()
        .Select(x => x.Value!.AsObject())
        .SingleOrDefault(x => (int)x["item_type"]! == type && (int)x["grade"]! == grade);
    internal JsonArray Options(int group) => data["random_options"]![group.ToString()]!.AsArray();
    internal JsonObject? EnchantLevel(int grade, int level) => data["enchant_levels"]!.AsArray().OfType<JsonObject>()
        .SingleOrDefault(x => (int)x["grade"]! == grade && (int)x["enchantLevel"]! == level);
    internal JsonObject? EnchantExp(int grade, int materialGrade) => data["enchant_exp"]!.AsArray().OfType<JsonObject>()
        .SingleOrDefault(x => (int)x["grade"]! == grade && (int)x["materialGrade"]! == materialGrade);
}
