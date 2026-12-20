using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Inventory;

public sealed record LobbyThemeContent(string SourceVersion, string BundleSha256, int DefaultTheme,
    IReadOnlyDictionary<int, int> Themes)
{
    public static LobbyThemeContent Load(string path, ItemIndexContent items)
    {
        var result = JsonSerializer.Deserialize<LobbyThemeContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        var known = items.Items.Where(x => x.ItemType == LobbyThemeService.ItemType).ToDictionary(x => x.ItemId);
        if (result is null || result.SourceVersion != items.ClientVersion || result.BundleSha256 != items.Source.BundleSha256 ||
            !result.Themes.Values.Contains(result.DefaultTheme) || !result.Themes.Keys.ToHashSet().SetEquals(known.Keys) ||
            result.Themes.Any(pair => known[pair.Key].UseValue != pair.Value || known[pair.Key].MaxStack != 1))
            throw new InvalidDataException("Lobby-theme definitions do not match the target item index.");
        return result;
    }
}

public sealed record LobbyThemes(IReadOnlyList<int> Owned, int Selected);
public sealed record LobbyThemeChange(LobbyThemes Themes, int Theme, InventoryAmount? Item = null);

public sealed class LobbyThemeService(IAccountReceiptStore accounts, LobbyThemeContent content)
{
    public const int ItemType = 801;
    public const string OwnedField = "lobbyThemeIDList";
    public const string SelectedField = "currentLobbyThemeID";

    public LobbyThemes Project(Account account) => new(
        (AccountProgressFragments.Read(account, OwnedField) as JsonArray)?.Select(node => (int)node!).ToArray() ?? [content.DefaultTheme],
        (int?)AccountProgressFragments.Read(account, SelectedField) ?? content.DefaultTheme);

    public Task<JsonObject?> ActivateAsync(AccountSession session, long serial, string? fingerprint,
        Func<LobbyThemeChange, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, "activate", fingerprint, (account, now) =>
        {
            var item = account.Items.SingleOrDefault(row => row.InstanceId == serial && row.ItemType == ItemType);
            if (item is not { Quantity: > 0 } || !content.Themes.TryGetValue(item.ItemId, out var theme)) return null;
            var themes = Project(account);
            if (!themes.Owned.Contains(theme))
            {
                themes = themes with { Owned = [.. themes.Owned, theme] };
                AccountProgressFragments.Save(account, OwnedField, OwnedThemes(themes));
            }
            return respond(new(themes, theme, InventoryChanges.Consume(account, item, 1)), now);
        }, token);

    public Task<JsonObject?> SelectAsync(AccountSession session, int theme, string? fingerprint,
        Func<LobbyThemeChange, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, "select", fingerprint, (account, now) =>
        {
            var themes = Project(account);
            if (!themes.Owned.Contains(theme)) return null;
            if (themes.Selected != theme)
                AccountProgressFragments.Save(account, SelectedField, JsonValue.Create(theme));
            return respond(new(themes with { Selected = theme }, theme), now);
        }, token);

    public static JsonArray OwnedThemes(LobbyThemes themes) => new(themes.Owned.Select(id => JsonValue.Create(id)).ToArray());

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string? fingerprint,
        Func<Account, long, JsonObject?> execute, CancellationToken token) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancellationToken) =>
        {
            var key = fingerprint is null ? null : $"lobby-theme:{operation}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancellationToken) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            var response = execute(account, now);
            if (response is not null && key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, token);
}
