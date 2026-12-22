using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record StageCollectionDrop(int GroupId, int ItemId, int Delta, int Quantity, int Points);
public sealed record StageCollectionView(IReadOnlyDictionary<int, int> Quantities, IReadOnlyDictionary<int, int> Points, int[] Claimed);
public sealed record StageCollectionClaim(StageCollectionView View, ShopReward? Reward, IReadOnlyList<AccountItem> Items);
public sealed record StageCollectionConversion(StageCollectionDrop Change, IReadOnlyList<AccountItem> Items);

public sealed class StageCollectionService(IGameAccountStore accounts, IAccountReceiptStore transactions,
    StageCollectionContent content, RewardInventory inventory, ComicCardService cards, Func<int, int>? random = null)
{
    private const string Field = "stageCollection";
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;

    public StageCollectionView Project(Account account)
    {
        var state = Read(account);
        return new(ReadAmounts(state["pieces"]), ReadAmounts(state["points"]), Claimed(state));
    }

    public Task<JsonObject?> InfoAsync(AccountSession session, Func<Account, StageCollectionView, long, JsonObject> respond,
        CancellationToken token) => accounts.ExecuteAsync<JsonObject>(session, (account, now) => respond(account, Project(account), now), token);

    public StageCollectionDrop? RollClear(Account account, int stageId, int stageType, long now)
    {
        var state = Read(account);
        var candidates = content.StageDrops[stageId].Concat(content.TypeDrops[stageType]).Distinct()
            .Select(id => content.Pieces[id]).Where(piece => Quantity(state, piece.CollectionId) < piece.CollectionQty).ToArray();
        if (candidates.Length == 0 || draw(100) >= content.DropPercent) return null;
        return Add(account, state, candidates.Length == 1 ? candidates[0] :
            WeightedRewardChoice.Pick(candidates, piece => piece.Weight, draw), 1);
    }

    // An independently approved draw must not mix in unrelated stage-specific candidates.
    internal StageCollectionDrop? RollSinglePiece(Account account, int pieceId)
    {
        var state = Read(account);
        var piece = content.Pieces[pieceId];
        return Quantity(state, pieceId) < piece.CollectionQty && draw(100) < content.DropPercent
            ? Add(account, state, piece, 1) : null;
    }

    internal StageCollectionDrop? RollWarClear(Account account, int stageId, int stageType, long now) =>
        content.WarDropStages?.Contains(stageId) == true ? RollClear(account, stageId, stageType, now) : null;

    public Task<JsonObject?> ClaimAsync(AccountSession session, int rewardId, string? fingerprint,
        Func<Account, StageCollectionClaim, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, "claim", fingerprint, (account, now) =>
        {
            var state = Read(account);
            var claimed = Claimed(state);
            if (!content.Rewards.TryGetValue(rewardId, out var rule) || Points(state, rule.CollectionGroupId) < rule.Point ||
                claimed.Contains(rewardId)) return null;
            ShopReward? reward = rule.RewardType > 0 ? new(rule.RewardType, rule.RewardValue, rule.RewardQty) : null;
            if (reward is not null && !inventory.CanGrantFixed(reward.Type, reward.Value)) return null;
            IReadOnlyList<AccountItem> items = reward is null ? [] : inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity);
            state["claimed"] = new JsonArray(claimed.Append(rewardId).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
            AccountProgressFragments.Save(account, Field, state);
            return respond(account, new(Project(account), reward, items), now);
        }, token);

    public Task<JsonObject?> ConvertAsync(AccountSession session, int collectionId, int quantity,
        IReadOnlyDictionary<long, long> materials, string? fingerprint,
        Func<Account, StageCollectionConversion, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, "convert", fingerprint, (account, now) =>
        {
            var state = Read(account);
            if (!content.Pieces.TryGetValue(collectionId, out var piece) || quantity <= 0 ||
                quantity > piece.CollectionQty - Quantity(state, collectionId) || !content.Recipes.Contains(collectionId)) return null;
            var costs = content.Recipes[collectionId].ToArray();
            var selected = Materials(account, materials, costs);
            if (selected is null || !MatchRecipe(costs, selected, quantity)) return null;

            if (selected.Any(row => row.Item.ItemType == ComicCardService.ItemType)) cards.RetainCollection(account);
            foreach (var (item, amount) in selected) InventoryChanges.Consume(account, item, amount);
            var change = Add(account, state, piece, quantity);
            return respond(account, new(change, selected.Select(row => row.Item).ToArray()), now);
        }, token);

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string? fingerprint,
        Func<Account, long, JsonObject?> execute, CancellationToken token) =>
        transactions.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancellationToken) =>
        {
            var key = fingerprint is null ? null : $"stageCollection:{operation}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancellationToken) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var response = execute(account, now);
            if (response is not null && key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    private List<(AccountItem Item, long Amount)>? Materials(Account account, IReadOnlyDictionary<long, long> amounts,
        StageCollectionRecipe[] costs)
    {
        var valid = costs.Select(row => row.Material).ToHashSet();
        var referencedStones = valid.Any(id => Iso8Service.IsIso8(content.Materials[id].ItemType))
            ? Iso8Service.ReferencedStones(account) : [];
        var selected = new List<(AccountItem Item, long Amount)>();
        foreach (var (serial, amount) in amounts)
        {
            // The client supplies its selected instances and quantities. Keep equipment references intact.
            var item = account.Items.SingleOrDefault(row => row.InstanceId == serial);
            if (item is null || !valid.Contains(item.ItemId) || item.ItemType != content.Materials[item.ItemId].ItemType ||
                item.Quantity < amount || amount <= 0) return null;
            var detail = JsonNode.Parse(item.DetailsJson);
            if ((long?)detail?["wear"] > 0 || referencedStones.Contains(item.InstanceId) ||
                item.ItemType == ComicCardService.ItemType && !cards.CanConsume(account, item)) return null;
            selected.Add((item, amount));
        }
        return selected;
    }

    private static bool MatchRecipe(StageCollectionRecipe[] costs, List<(AccountItem Item, long Amount)> selected, int quantity)
    {
        var byId = selected.GroupBy(row => row.Item.ItemId).ToDictionary(group => group.Key, group => group.Sum(row => row.Amount));
        foreach (var cost in costs.Where(row => row.MaterialGroup == 0))
            if (byId.GetValueOrDefault(cost.Material) != (long)cost.Qty * quantity) return false;
        foreach (var group in costs.Where(row => row.MaterialGroup != 0).GroupBy(row => row.MaterialGroup))
        {
            var equivalents = 0L;
            foreach (var alternative in group)
            {
                var amount = byId.GetValueOrDefault(alternative.Material);
                if (amount % alternative.Qty != 0) return false;
                equivalents += amount / alternative.Qty;
            }
            if (equivalents != quantity) return false;
        }
        return true;
    }

    private static StageCollectionDrop Add(Account account, JsonObject state, StageCollectionPiece piece, int amount)
    {
        var pieces = state["pieces"] as JsonObject;
        if (pieces is null) state["pieces"] = pieces = new JsonObject();
        var points = state["points"] as JsonObject;
        if (points is null) state["points"] = points = new JsonObject();
        var quantity = checked(Quantity(state, piece.CollectionId) + amount);
        var total = checked(Points(state, piece.CollectionGroupId) + amount * piece.Point);
        pieces[Key(piece.CollectionId)] = quantity;
        points[Key(piece.CollectionGroupId)] = total;
        AccountProgressFragments.Save(account, Field, state);
        return new(piece.CollectionGroupId, piece.CollectionId, amount, quantity, total);
    }

    private static JsonObject Read(Account account) => AccountProgressFragments.Read(account, Field)?.AsObject() ?? new();
    private static int Quantity(JsonObject state, int collectionId) => (int?)state["pieces"]?[Key(collectionId)] ?? 0;
    private static int Points(JsonObject state, int groupId) => (int?)state["points"]?[Key(groupId)] ?? 0;
    private static int[] Claimed(JsonObject state) => state["claimed"] is JsonArray rows ? rows.Select(row => (int)row!).ToArray() : [];
    private static Dictionary<int, int> ReadAmounts(JsonNode? node) => node is JsonObject rows
        ? rows.ToDictionary(row => int.Parse(row.Key, CultureInfo.InvariantCulture), row => (int)row.Value!) : [];
    private static string Key(int value) => value.ToString(CultureInfo.InvariantCulture);
}
