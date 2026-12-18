using System.Text.Json.Nodes;

namespace MFFemulator.Game.Accounts;

internal static class AccountProgressFragments
{
    internal static JsonNode? Read(Account account, string name) =>
        account.Progress.SingleOrDefault(x => x.Name == name) is { } row ? JsonNode.Parse(row.ValueJson) : null;

    internal static void Save(Account account, string name, JsonNode value)
    {
        var json = value.ToJsonString();
        var row = account.Progress.SingleOrDefault(x => x.Name == name);
        if (row is null) account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = name, ValueJson = json });
        else row.ValueJson = json;
    }
}
