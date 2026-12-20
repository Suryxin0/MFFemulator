using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Social;

public sealed record FriendLists(FriendPlayer[] Friends, FriendPlayer[] Requests, FriendPlayer[] Suggestions,
    IReadOnlyDictionary<long, FriendPointStatus> PointStatuses);
public sealed record RemovedFriend(long AccountId, int DeleteCount);
public enum FriendListKind { Friends, Requests, Suggestions }
public enum FriendChange { Request, Accept, Refuse }

public sealed class ActiveFriendships(IFriendshipStore store)
{
    public Task<T?> ReadListsAsync<T>(AccountSession session, FriendListKind kind, int recommendationLimit,
        Func<FriendLists, long, T> project, CancellationToken token) where T : class =>
        store.ReadFriendshipAsync<T>(session, async (transaction, now, cancellationToken) =>
        {
            var pairs = await transaction.CurrentPairsAsync(cancellationToken);
            var friends = pairs.Where(pair => pair.Accepted).Select(pair => pair.OtherAccount(session.AccountId)).ToHashSet();
            var requests = pairs.Where(pair => !pair.Accepted && pair.RequestedBy != session.AccountId)
                .Select(pair => pair.RequestedBy).ToHashSet();
            var players = await transaction.PlayersAsync(kind == FriendListKind.Friends ? friends.ToArray() : null, cancellationToken);
            var exclude = pairs.Select(pair => pair.OtherAccount(session.AccountId)).ToHashSet();
            var suggestions = kind == FriendListKind.Friends ? [] : players
                .Where(player => player.AccountId != session.AccountId && !exclude.Contains(player.AccountId))
                .Take(recommendationLimit).ToArray();
            var day = ShopService.ResetDay(now);
            var gifts = kind == FriendListKind.Friends ? await transaction.PointGiftsAsync(day, cancellationToken) : [];
            return project(new(
                kind == FriendListKind.Friends ? players : [],
                kind == FriendListKind.Requests ? players.Where(player => requests.Contains(player.AccountId)).ToArray() : [],
                suggestions,
                friends.ToDictionary(peer => peer, peer => FriendshipPoints.Status(peer, session.AccountId, gifts, day))), now);
        }, token);

    public Task<T?> SearchAsync<T>(AccountSession session, string nickname, Func<FriendPlayer?, long, T> project,
        CancellationToken token) where T : class =>
        store.ReadFriendshipAsync<T>(session, async (transaction, now, cancellationToken) =>
        {
            var players = await transaction.PlayersAsync(null, cancellationToken);
            return project(players.FirstOrDefault(peer => PlayerProfile.Nickname(peer.AccountId, peer.NicknameJson) == nickname), now);
        }, token);

    public Task<T?> VisitAsync<T>(AccountSession session, long targetId, Func<Account, long, T> project,
        CancellationToken token) where T : class =>
        store.ReadFriendshipAsync<T>(session, async (transaction, now, cancellationToken) =>
        {
            var target = await transaction.PublicProfileSourceAsync(targetId, cancellationToken);
            return target is null ? null : project(target, now);
        }, token);

    public Task<JsonObject?> ChangeAsync(AccountSession session, long[]? targets, FriendChange change, string? key,
        Func<long[], long, JsonObject?> project, CancellationToken token) =>
        MutateAsync(session, key, async (account, transaction, now, cancellationToken) =>
        {
            var pairs = await transaction.CurrentPairsAsync(cancellationToken);
            if (change == FriendChange.Request)
            {
                var outgoing = await transaction.PlayersAsync(targets!, cancellationToken);
                var byPeer = pairs.ToDictionary(pair => pair.OtherAccount(account.Id));
                var requested = new List<long>();
                foreach (var target in outgoing.Where(row => row.AccountId != account.Id))
                {
                    if (byPeer.TryGetValue(target.AccountId, out var pair))
                    {
                        if (pair.Accepted || pair.RequestedBy != account.Id) continue;
                    }
                    else transaction.Add(Friendship.Request(account.Id, account.Generation, target));
                    requested.Add(target.AccountId);
                }
                return project(requested.ToArray(), now);
            }

            var chosen = targets?.ToHashSet();
            var answered = new List<long>();
            foreach (var pair in pairs.Where(pair => !pair.Accepted && pair.RequestedBy != account.Id &&
                         (chosen is null || chosen.Contains(pair.RequestedBy))))
            {
                if (change == FriendChange.Accept) pair.Accepted = true;
                else transaction.Remove(pair);
                answered.Add(pair.RequestedBy);
            }
            return project(answered.ToArray(), now);
        }, token);

    public Task<JsonObject?> DeleteAsync(AccountSession session, long targetId, string? key,
        Func<RemovedFriend, long, JsonObject> project, CancellationToken token) =>
        MutateAsync(session, key, async (account, transaction, now, cancellationToken) =>
        {
            var pairs = await transaction.CurrentPairsAsync(cancellationToken);
            var pair = pairs.SingleOrDefault(row => row.Accepted && row.OtherAccount(account.Id) == targetId);
            if (pair is null) return null;
            transaction.Remove(pair);

            var profile = AccountProgressFragments.Read(account, "accountInfo")!.AsObject();
            const long day = 86_400;
            var currentDay = EmblemService.NextReset(now) - day;
            var deletes = (long?)profile["lastDeleteBuddyTime"] >= currentDay ? (int?)profile["deleteBuddyCount"] ?? 0 : 0;
            var count = checked(deletes + 1);
            profile["lastDeleteBuddyTime"] = now;
            profile["deleteBuddyCount"] = count;
            AccountProgressFragments.Save(account, "accountInfo", profile);
            return project(new(targetId, count), now);
        }, token);

    private Task<JsonObject?> MutateAsync(AccountSession session, string? key,
        Func<Account, IFriendshipTransaction, long, CancellationToken, Task<JsonObject?>> execute, CancellationToken token) =>
        store.ExecuteFriendshipAsync<JsonObject>(session, async (account, transaction, receipts, now, cancellationToken) =>
        {
            if (key is not null && await receipts.FindAsync(key, cancellationToken) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();

            var result = await execute(account, transaction, now, cancellationToken);
            if (result is not null && key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, token);
}
