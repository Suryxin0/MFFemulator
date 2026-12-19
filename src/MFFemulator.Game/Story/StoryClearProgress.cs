using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Story;

// E17 Login and StagePlayInfo.StageClearInfo.LoadJson use {id, cc, br}.
// themeInfo carries first rewards; stageClearInfo carries unlock prerequisites.
public static class StoryClearProgress
{
    public const string EmptyClearHistory = "{\"stageClearInfo\":[]}";

    public static JsonObject Project(Account account, JsonObject? story = null)
    {
        var progress = account.Progress.Single(x => x.Name == "stagePlayInfo");
        var projected = JsonNode.Parse(progress.ValueJson)!.AsObject();
        story ??= account.Progress.SingleOrDefault(x => x.Name == "story") is { } saved
            ? JsonNode.Parse(saved.ValueJson)!.AsObject() : null;
        if (story?["runs"] is not JsonObject runs) return projected;
        var clears = projected["stageClearInfo"]!.AsArray();
        // Older M3 databases committed receipts but omitted stageClearInfo.
        // Fill missing entries only, preserving imported and existing records.
        foreach (var group in runs.Select(x => x.Value!).Where(Succeeded)
                     .GroupBy(x => x["stageID"]!.GetValue<int>()))
        {
            if (clears.Any(x => x!["id"]!.GetValue<int>() == group.Key)) continue;
            clears.Add(new JsonObject { ["id"] = group.Key, ["cc"] = group.Count(),
                ["br"] = group.Max(Rank) });
        }
        return projected;
    }

    public static void RecordClear(Account account, JsonObject stageInfo, int stageId, int rank, int count = 1)
    {
        var clears = stageInfo["stageClearInfo"]!.AsArray();
        var clear = clears.SingleOrDefault(x => x!["id"]!.GetValue<int>() == stageId);
        if (clear is null)
            clears.Add(new JsonObject { ["id"] = stageId, ["cc"] = count, ["br"] = rank });
        else
        {
            clear["cc"] = checked(clear["cc"]!.GetValue<int>() + count);
            clear["br"] = Math.Max(clear["br"]!.GetValue<int>(), rank);
        }
        Save(account, stageInfo);
    }

    internal static bool HasCleared(JsonObject stageInfo, int stageId) =>
        stageInfo["stageClearInfo"]!.AsArray().OfType<JsonObject>()
            .Any(row => (int?)row["id"] == stageId && (int?)row["cc"] > 0);

    public static void Save(Account account, JsonObject stageInfo) =>
        account.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson = stageInfo.ToJsonString();

    private static bool Succeeded(JsonNode run) => run["finish"] is not null &&
        (run["cleared"]?.GetValue<bool>() ?? run["finish"]?["desc"]?["Hero"] is JsonArray { Count: > 0 });

    // Old receipts did not store aliveCnt. Recover proven completion, leaving
    // unknown rank neutral instead of equating selected heroes with survivors.
    private static int Rank(JsonNode run) => run["clearRank"]?.GetValue<int>() ?? 0;
}
