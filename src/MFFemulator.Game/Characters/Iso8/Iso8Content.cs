using System.Text.Json.Nodes;

namespace MFFemulator.Game.Characters;

/// <summary>Versioned ISO-8 tables extracted from the 12.4.1 text bundle.</summary>
public sealed class Iso8Content
{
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
