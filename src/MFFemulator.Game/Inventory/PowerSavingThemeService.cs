using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Inventory;

public sealed record PowerSavingThemes(IReadOnlyList<int> Owned, int Selected);
public sealed record PowerSavingThemeChange(int Theme, InventoryAmount? Item = null);

public sealed class PowerSavingThemeService(IHeroGrowthAccountStore accounts, ItemIndexContent inventory, int defaultTheme)
{
    public const int ItemType = 800;
    private const string Field = "powerSavingThemes";
    private readonly Dictionary<int, int> themes = inventory.Items.Where(row => row.ItemType == ItemType)
        .ToDictionary(row => row.ItemId, row => row.UseValue);

    public PowerSavingThemes Project(Account account)
    {
        var state = AccountProgressFragments.Read(account, Field);
        var owned = (state?["owned"] as JsonArray)?.Select(node => (int)node!).ToArray() ?? [defaultTheme];
        return new(owned, (int?)state?["selected"] ?? defaultTheme);
    }

    public Task<JsonObject?> ActivateAsync(AccountSession session, long serial, string fingerprint,
        Func<PowerSavingThemeChange, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "theme:activate:" + fingerprint;
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var item = account.Items.SingleOrDefault(row => row.InstanceId == serial && row.ItemType == ItemType && row.Quantity > 0);
            if (item is null || !themes.TryGetValue(item.ItemId, out var theme)) return null;
            var state = AccountProgressFragments.Read(account, Field)?.AsObject() ?? new JsonObject();
            var owned = Project(account).Owned;
            if (!owned.Contains(theme))
            {
                state["owned"] = new JsonArray(owned.Append(theme).Select(id => (JsonNode)JsonValue.Create(id)!).ToArray());
                AccountProgressFragments.Save(account, Field, state);
            }
            var result = respond(new(theme, InventoryChanges.Consume(account, item, 1)), now);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, cancellationToken);

    public Task<JsonObject?> SelectAsync(AccountSession session, int theme, string? fingerprint,
        Func<PowerSavingThemeChange, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : "theme:select:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            if (!Project(account).Owned.Contains(theme)) return null;
            var state = AccountProgressFragments.Read(account, Field)?.AsObject() ?? new JsonObject();
            state["selected"] = theme;
            AccountProgressFragments.Save(account, Field, state);
            var result = respond(new(theme), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, cancellationToken);
}
