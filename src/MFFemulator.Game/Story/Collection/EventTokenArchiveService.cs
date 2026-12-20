using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record EventTokenGroupState(int GroupId, int[] CollectedIds, bool Claimed);
public sealed record EventTokenClaim(IReadOnlyList<EventTokenGroupState> Groups, ArchiveTokenReward Reward,
    IReadOnlyList<AccountItem> Items);

public sealed class EventTokenArchiveService(IGameAccountStore accounts, IAccountReceiptStore transactions,
    StageCollectionContent content, RewardInventory inventory)
{
    public const int TokenItemType = 601;
    private const string Field = "eventTokenArchive";

    public IReadOnlyList<EventTokenGroupState> Project(Account account)
    {
        var state = Read(account);
        var obtained = ReadIds(state["obtainedItems"]).ToHashSet();
        obtained.UnionWith(account.Items.Where(item => item.ItemType == TokenItemType && item.Quantity > 0)
            .Select(item => item.ItemId));
        var claimed = ReadIds(state["claimedGroups"]).ToHashSet();
        return content.Tokens.OrderBy(group => group.Key)
            .Select(group => new EventTokenGroupState(group.Key,
                group.Where(token => obtained.Contains(token.ItemId)).Select(token => token.CollectionId).ToArray(),
                claimed.Contains(group.Key)))
            .Where(group => group.Claimed || group.CollectedIds.Length > 0).ToArray();
    }

    public Task<JsonObject?> InfoAsync(AccountSession session,
        Func<IReadOnlyList<EventTokenGroupState>, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAsync<JsonObject>(session, (account, now) => respond(Project(account), now), token);

    public Task<JsonObject?> ClaimAsync(AccountSession session, int groupId, string? fingerprint,
        Func<EventTokenClaim, long, JsonObject> respond, CancellationToken token) =>
        transactions.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancel) =>
        {
            var key = fingerprint is null ? null : $"eventTokenArchive:claim:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancel) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var group = Project(account).SingleOrDefault(group => group.GroupId == groupId);
            if (group is null || group.Claimed || group.CollectedIds.Length != content.Tokens[groupId].Count() ||
                !content.TokenRewards.TryGetValue(groupId, out var reward) || reward.RewardType == 0 ||
                !inventory.CanGrantFixed(reward.RewardType, reward.RewardValue))
                return null;
            var items = inventory.GrantFixed(account, reward.RewardType, reward.RewardValue, reward.RewardQty);
            var state = Read(account);
            Append(state, "claimedGroups", groupId);
            AccountProgressFragments.Save(account, Field, state);
            var response = respond(new(Project(account), reward, items), now);
            if (key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    internal static void RememberOwnedToken(Account account, int itemId)
    {
        var state = Read(account);
        if (ReadIds(state["obtainedItems"]).Contains(itemId)) return;
        Append(state, "obtainedItems", itemId);
        AccountProgressFragments.Save(account, Field, state);
    }

    private static JsonObject Read(Account account) =>
        AccountProgressFragments.Read(account, Field)?.AsObject() ?? new();

    private static IEnumerable<int> ReadIds(JsonNode? node) => node is JsonArray ids
        ? ids.Select(id => (int)id!) : [];

    private static void Append(JsonObject state, string field, int id)
    {
        if (state[field] is not JsonArray ids) state[field] = ids = new JsonArray();
        ids.Add(id);
    }
}
