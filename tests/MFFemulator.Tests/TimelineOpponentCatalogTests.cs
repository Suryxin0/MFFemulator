using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Timeline;

namespace MFFemulator.Tests;

public sealed class TimelineOpponentCatalogTests
{
    private static readonly TimelineContent Content = new(1, "12.4.1", "fixture-hash", 5, 12, 112, 3,
        Enumerable.Range(1, 6).Select(id => new TimelineLeague(id, 0, 0, id, 0, 0, id, 0)).ToArray());

    [Fact]
    public void SelectionPrefersTheCurrentLeagueAndUsesTheHighestAvailableLeagueAboveThePool()
    {
        var path = Path.GetTempFileName();
        try
        {
            const long first = 2_100_010_001;
            const long second = 2_100_010_002;
            const long gold = 2_100_030_001;
            Write(path, Row(first, 1), Row(second, 1), Row(gold, 3));
            var catalog = TimelineOpponentCatalog.Load(path, Content);
            Assert.Equal(new[] { first, second }, catalog.Candidates(1).Select(row => row.Id));
            Assert.Equal(second, Assert.Single(catalog.Candidates(1, first)).Id);
            Assert.Equal(gold, Assert.Single(catalog.Candidates(6, gold)).Id);
            Assert.Null(catalog.Find(1));

            var opponent = Assert.IsType<TimelineOfflineOpponent>(catalog.Find(first));
            var summary = opponent.Snapshot(full: false);
            Assert.Equal(first, (long)summary["uID"]!);
            Assert.Equal("时间线对手 1-001", Encoding.UTF8.GetString(Convert.FromBase64String((string)summary["nick"]!)));
            Assert.Equal(1, (int)summary["leagueID"]!);
            Assert.Equal(1_000, (int)summary["arenaPoint"]!);
            Assert.Null(summary["isoData"]);
            Assert.Null(summary["hero1"]!["skill"]);

            var full = opponent.Snapshot();
            Assert.NotNull(full["isoData"]);
            Assert.NotNull(full["hero1"]!["skill"]);
            full["hero1"]!["id"] = 123;
            Assert.Equal(1000101, (int)opponent.Snapshot()["hero1"]!["id"]!);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void CatalogLoadGuardsVersionIdentityAndTheOptionalFile()
    {
        var path = Path.GetTempFileName();
        try
        {
            Write(path, Row(2_100_010_001, 1));
            Assert.Throws<InvalidDataException>(() => TimelineOpponentCatalog.Load(path, Content with { BundleSha256 = "different" }));

            Write(path, Row(1, 1));
            Assert.Throws<InvalidDataException>(() => TimelineOpponentCatalog.Load(path, Content));

            Write(path, Row(2_100_010_001, 1), Row(2_100_010_001, 1));
            Assert.Throws<InvalidDataException>(() => TimelineOpponentCatalog.Load(path, Content));

            File.Delete(path);
            Assert.Empty(TimelineOpponentCatalog.Load(path, Content).Candidates(1));
        }
        finally { File.Delete(path); }
    }

    private static void Write(string path, params JsonObject[] rows) => File.WriteAllText(path, new JsonObject
    {
        ["schemaVersion"] = 1,
        ["sourceClientVersion"] = "12.2.0",
        ["targetClientVersion"] = Content.SourceVersion,
        ["targetBundleSha256"] = Content.BundleSha256,
        ["opponents"] = new JsonArray(rows),
    }.ToJsonString());

    private static JsonObject Row(long id, int league) => new()
    {
        ["id"] = id,
        ["leagueId"] = league,
        ["arenaPoint"] = 1_000,
        ["snapshot"] = new JsonObject
        {
            ["hero1"] = new JsonObject { ["id"] = 1000101, ["lv"] = 5, ["skill"] = new JsonArray(100010101) },
            ["hero2"] = new JsonObject { ["id"] = 1000201 },
            ["hero3"] = new JsonObject { ["id"] = 1000301 },
            ["isoData"] = new JsonArray(),
        },
    };
}
