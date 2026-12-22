using System.Text.Json.Nodes;

namespace MFFemulator.Game.Accounts;

public sealed record ShopLoyalty(int Id, int Threshold, IReadOnlySet<int> Items, IReadOnlyList<ShopReward> Preferred)
{
    private const string State = "pAd";

    public static JsonArray Read(Account account) =>
        AccountProgressFragments.Read(account, State)?.AsArray() ?? new JsonArray();

    internal int Count(Account account) => (int?)Find(Read(account))?["count"] ?? 0;

    internal int Advance(int count, IEnumerable<ShopReward> rewards) =>
        rewards.Any(row => row.Type == 100 && Items.Contains(row.Value)) ? 0 : Math.Min(count + 1, Threshold);

    internal void Record(Account account, int count)
    {
        var rows = Read(account);
        var row = Find(rows);
        if (row is null) rows.Add(new JsonObject { ["id"] = Id, ["count"] = count });
        else row["count"] = count;
        AccountProgressFragments.Save(account, State, rows);
    }

    private JsonObject? Find(JsonArray rows) => rows.OfType<JsonObject>().SingleOrDefault(row => (int?)row["id"] == Id);
}
