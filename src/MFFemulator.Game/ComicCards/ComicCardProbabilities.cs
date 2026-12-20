using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace MFFemulator.Game.Accounts;

public sealed class ComicCardProbabilities
{
    private const int Scale = 1_000_000;
    private readonly Dictionary<int, Outcome[]> upgrade;
    private readonly Dictionary<int, Outcome[]> convert;
    private readonly Outcome[] colors;

    private ComicCardProbabilities(Dictionary<int, Outcome[]> upgrade, Dictionary<int, Outcome[]> convert, Outcome[] colors)
    {
        this.upgrade = upgrade;
        this.convert = convert;
        this.colors = colors;
    }

    public static ComicCardProbabilities Load(string path, ComicCardContent content)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var json = JsonDocument.Parse(gzip);
        var root = json.RootElement;
        if (root.GetProperty("schema_version").GetInt32() != 1 ||
            root.GetProperty("clientVersion").GetString() != content.SourceVersion)
            throw new InvalidDataException("Comic-card probabilities do not match the content version.");

        var revision = root.GetProperty("probVersion").GetString();
        var lobby = root.GetProperty("partitions").GetProperty("2");
        JsonElement Rows(int category)
        {
            var partition = lobby.GetProperty(category.ToString(CultureInfo.InvariantCulture)).GetProperty("0");
            if (partition.GetProperty("probVersion").GetString() != revision ||
                partition.GetProperty("categoryType").GetInt32() != 2 ||
                partition.GetProperty("category1").GetInt32() != category ||
                partition.GetProperty("category2").GetInt32() != 0)
                throw new InvalidDataException("Comic-card probability partition does not match its index.");
            return partition.GetProperty("rows");
        }

        Dictionary<int, Outcome[]> ReadQuality(int category) =>
            Enumerable.Range(1, content.MaxGrade).ToDictionary(grade => grade, grade =>
                ReadOutcomes(Rows(category), category, grade, 1, "", Enumerable.Range(1,
                    category == 2 && grade == content.MaxGrade ? content.MaxQuality : content.MaxQuality - 1), Scale));

        var awakenRows = Rows(15);
        foreach (var stage in content.Awaken.Values)
        {
            // Check the candidates and weights in the corresponding static group.
            var key = stage.Slot * 100 + stage.Quality;
            var actual = awakenRows.EnumerateArray().Where(row => IsGroup(row, 15, key))
                .Select(row => (
                    Type: row.GetProperty("type").GetInt32(),
                    Value: int.Parse(row.GetProperty("value").GetString()!, CultureInfo.InvariantCulture),
                    Min: row.GetProperty("min").GetInt32(), Max: row.GetProperty("max").GetInt32(),
                    Weight: row.GetProperty("prob").GetInt32())).Order().ToArray();
            var expected = content.Options[stage.Options]
                .Select(row => (row[1] == 0 ? 3 : 4, row[1] == 0 ? row[0] : row[1], row[2], row[3], row[4] * 100))
                .Order();
            if (!actual.SequenceEqual(expected))
                throw new InvalidDataException("Published card crafting options do not match static candidates.");
        }

        return new(ReadQuality(1), ReadQuality(2), ReadOutcomes(awakenRows, 15, 1, 6,
            "CARD_AWAKEN_COLOR_", Enumerable.Range(1, 3), Scale - 1));
    }

    private static bool IsGroup(JsonElement row, int category, int group) =>
        row.GetProperty("cType").GetInt32() == 2 && row.GetProperty("c1").GetInt32() == category &&
        row.GetProperty("c2").GetInt32() == group;

    private static Outcome[] ReadOutcomes(JsonElement rows, int category, int group, int type, string prefix,
        IEnumerable<int> expected, int total)
    {
        var outcomes = rows.EnumerateArray().Where(row => IsGroup(row, category, group)).Select(row =>
        {
            var value = row.GetProperty("value").GetString() ?? "";
            if (!value.StartsWith(prefix, StringComparison.Ordinal) ||
                !int.TryParse(value.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                row.GetProperty("type").GetInt32() != type || row.GetProperty("format").GetInt32() != 0 ||
                row.GetProperty("min").GetInt32() != 0 || row.GetProperty("max").GetInt32() != 0)
                throw new InvalidDataException("Invalid published comic-card probability candidate.");
            return new Outcome(id, row.GetProperty("prob").GetInt32());
        }).ToArray();
        if (!outcomes.Select(x => x.Value).Order().SequenceEqual(expected) ||
            outcomes.Any(x => x.Weight < 0) || outcomes.Sum(x => x.Weight) != total)
            throw new InvalidDataException("Invalid published comic-card probability group.");
        return outcomes;
    }

    internal int DrawQuality(int grade, Func<int, int> draw) => Select(upgrade[grade], draw);
    internal int ConvertQuality(int grade, Func<int, int> draw) => Select(convert[grade], draw);
    internal int AwakenColor(Func<int, int> draw) => Select(colors, draw);

    public ComicCardProbabilities ConfigureProbabilities(
        Func<int, Outcome[], Outcome[]> upgradeWeights, Func<int, Outcome[], Outcome[]> convertWeights,
        Func<Outcome[], Outcome[]> colorWeights) =>
        new(upgrade.ToDictionary(pair => pair.Key, pair => upgradeWeights(pair.Key, pair.Value)),
            convert.ToDictionary(pair => pair.Key, pair => convertWeights(pair.Key, pair.Value)), colorWeights(colors));

    private static int Select(Outcome[] outcomes, Func<int, int> draw)
    {
        // Keep the original million-point weights. An unassigned point
        // triggers a new draw locally, without allocating it to a candidate.
        while (true)
        {
            var roll = draw(Scale);
            foreach (var outcome in outcomes)
            {
                roll -= outcome.Weight;
                if (roll < 0) return outcome.Value;
            }
        }
    }

    public sealed record Outcome(int Value, int Weight);
}
