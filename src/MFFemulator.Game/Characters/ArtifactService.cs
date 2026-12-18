using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

// These operations share the existing account write/receipt transaction.
// The two representations (independent bag row, one embedded hero slot)
// are changed together; no game-state writes happen outside that boundary.
public sealed partial class ArtifactService
{
    public const int ItemType = 8;
    private readonly IHeroGrowthAccountStore accounts;
    private readonly ArtifactContent content;
    private readonly ItemIndexContent index;
    private readonly ArtifactPrimaryWeights weights;
    private readonly Func<int, int> draw;

    public ArtifactService(IHeroGrowthAccountStore accounts, ArtifactContent content, ItemIndexContent index, ArtifactPrimaryWeights weights,
        Func<int, int>? random = null)
    {
        this.accounts = accounts;
        this.content = content;
        this.index = index;
        this.weights = weights;
        draw = random ?? RandomNumberGenerator.GetInt32;
    }

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        CancellationToken cancellationToken = default) => ExecuteAsync(session, operation, p, account => operation switch
        {
            "UseItem" when N(p, "itemType", out var kind) && kind == ItemType => Equip(account, p),
            "UnequipArtifact" => Unequip(account, p),
            "EnchantArtifact" => EnhanceArtifact(account, p),
            "ChangeArtifactOption" => RerollArtifact(account, p),
            "DisassembleArtifact" => Disassemble(account, p),
            _ => null,
        }, cancellationToken);

    public Task<JsonObject?> SetLockAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        long serial, bool locked, CancellationToken cancellationToken = default) =>
        ExecuteAsync(session, operation, p, account => Lock(account, serial, locked), cancellationToken);

    public Task<JsonObject?> SellAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        IReadOnlyDictionary<long, long> quantities, CancellationToken cancellationToken = default) =>
        ExecuteAsync(session, operation, p, account => Sell(account, quantities), cancellationToken);

    public Task<JsonObject?> ConvertAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        IReadOnlyList<long> serials, CancellationToken cancellationToken = default) =>
        ExecuteAsync(session, operation, p, account => Convert(account, serials), cancellationToken);

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> p,
        Func<Account, JsonObject?> mutate, CancellationToken cancellationToken)
        => accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "artifact:" + operation + ":" + System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(p.Where(x => x.Key != "uID").OrderBy(x => x.Key, StringComparer.Ordinal)))));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            if (mutate(account) is not { } desc) return null;
            desc["ugi"] = CurrencyChanges.Project(account);
            var receipt = new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = receipt.ToJsonString() });
            return receipt;
        }, cancellationToken);

    private AccountItem? FindArtifact(Account account, long serial) =>
        serial > 0 ? account.Items.SingleOrDefault(x => x.ItemType == ItemType && x.Quantity == 1 &&
            x.InstanceId == serial && content.Items.ContainsKey(x.ItemId) &&
            (int?)JsonNode.Parse(x.DetailsJson)?["wear"] != 1) : null;

    private static JsonObject ProjectItem(AccountItem item)
    {
        var node = JsonNode.Parse(item.DetailsJson)!.AsObject();
        node["isn"] = item.InstanceId;
        node["id"] = item.ItemId;
        node["type"] = item.ItemType;
        node["qty"] = item.Quantity;
        return node;
    }

    private static bool N(IReadOnlyDictionary<string, string> p, string key, out int value) =>
        int.TryParse(p.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    private static bool L(IReadOnlyDictionary<string, string> p, string key, out long value) =>
        long.TryParse(p.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
