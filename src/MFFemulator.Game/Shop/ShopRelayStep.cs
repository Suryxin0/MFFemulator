using System.Globalization;
using System.Text.Json.Nodes;

namespace MFFemulator.Game.Accounts;

public sealed record ShopRelayStep(int Group, int Step, bool Select)
{
    private const string State = "rgl";

    public static JsonArray Read(Account account) =>
        AccountProgressFragments.Read(account, State)?.AsArray() ?? new JsonArray();

    internal bool CanBuy(Account account) =>
        ((int?)Find(Read(account))?["stepID"] ?? 0) == Step - 1;

    internal void Record(Account account, int goods)
    {
        var rows = Read(account);
        var row = Find(rows);
        if (row is null)
        {
            row = new JsonObject { ["groupID"] = Group, ["buyGoodsID"] = new JsonArray() };
            rows.Add(row);
        }
        row["stepID"] = Step;
        if (Select)
        {
            var purchases = row["buyGoodsID"] as JsonArray;
            if (purchases is null)
            {
                purchases = new JsonArray();
                row["buyGoodsID"] = purchases;
            }
            purchases.Add(new JsonObject { [Step.ToString(CultureInfo.InvariantCulture)] = goods });
        }
        AccountProgressFragments.Save(account, State, rows);
    }

    private JsonObject? Find(JsonArray rows) =>
        rows.OfType<JsonObject>().SingleOrDefault(row => (int?)row["groupID"] == Group);
}
