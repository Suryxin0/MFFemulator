using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Social;

public sealed class FriendPointGift
{
    public long SenderId { get; init; }
    public int SenderGeneration { get; init; }
    public long RecipientId { get; init; }
    public int RecipientGeneration { get; init; }
    public long DayEnding { get; init; }
    public int Amount { get; init; }
    public int Received { get; set; }
}

public sealed record FriendPointStatus(long AccountId, long NextSend, long Pending);
public sealed record FriendPointResult(int Balance, int Earned, FriendPointStatus[] Statuses, long[] Cleared);

public sealed class FriendshipPoints(IFriendshipStore store)
{
    private const int GiftAmount = 50;
    private const int DailyReceiptLimit = 1500;
    private const int BalanceLimit = 2000;

    public Task<JsonObject?> TransferAsync(AccountSession session, long target, bool receive, string? key,
        Func<FriendPointResult, long, JsonObject> project, CancellationToken token) =>
        store.ExecuteFriendshipAsync<JsonObject>(session, async (account, transaction, receipts, now, ct) =>
        {
            var day = ShopService.ResetDay(now);
            var pairs = await transaction.CurrentPairsAsync(ct);
            var friends = pairs.Where(pair => pair.Accepted).ToDictionary(pair => pair.OtherAccount(account.Id));
            var targets = target == -1 ? friends.Keys.Order().ToArray() : friends.ContainsKey(target) ? [target] : [];
            var gifts = await transaction.PointGiftsAsync(day, ct);
            var profile = AccountProgressFragments.Read(account, "accountInfo")!.AsObject();
            var balance = (int?)profile["friendshipPoint"] ?? 0;
            if (key is not null && await receipts.FindAsync(key, ct) is { } previous)
            {
                var replay = JsonNode.Parse(previous.ValueJson)!.AsObject();
                replay["desc"]![receive ? "friendshipPoint" : "ePt"] = balance;
                return replay;
            }

            var earned = 0;
            long[] cleared = [];
            FriendPointStatus[] statuses = [];
            if (receive)
            {
                var last = (long?)profile["lastEarningTimeOfBuddyPoint"];
                var daily = last >= day - 86_400 && last < day ? (int?)profile["earningBuddyPoint"] ?? 0 : 0;
                var remaining = Math.Max(0, Math.Min(DailyReceiptLimit - daily, BalanceLimit - balance));
                var offered = gifts.Where(row => row.RecipientId == account.Id && targets.Contains(row.SenderId))
                    .OrderBy(row => row.DayEnding).ThenBy(row => row.SenderId).ToArray();
                foreach (var gift in offered)
                {
                    if (remaining == 0) break;
                    var taken = Math.Min(remaining, gift.Amount - gift.Received);
                    gift.Received += taken;
                    earned += taken;
                    remaining -= taken;
                }
                if (earned > 0)
                {
                    balance += earned;
                    profile["friendshipPoint"] = balance;
                    profile["earningBuddyPoint"] = daily + earned;
                    profile["lastEarningTimeOfBuddyPoint"] = now;
                    AccountProgressFragments.Save(account, "accountInfo", profile);
                }
                cleared = offered.GroupBy(row => row.SenderId).Where(rows => rows.All(row => row.Received == row.Amount))
                    .Select(rows => rows.Key).ToArray();
            }
            else
            {
                var sent = gifts.Where(row => row.SenderId == account.Id && row.DayEnding == day)
                    .Select(row => row.RecipientId).ToHashSet();
                foreach (var peer in targets.Where(peer => !sent.Contains(peer)))
                {
                    var pair = friends[peer];
                    transaction.Add(new FriendPointGift
                    {
                        SenderId = account.Id, SenderGeneration = account.Generation, RecipientId = peer,
                        RecipientGeneration = pair.FirstAccountId == peer ? pair.FirstGeneration : pair.SecondGeneration,
                        DayEnding = day, Amount = GiftAmount,
                    });
                    DailyAchievementEvents.Record(account, DailyAchievementActivity.FriendPointSent);
                }
                statuses = targets.Select(peer => Status(peer, account.Id, gifts, day) with { NextSend = day }).ToArray();
            }
            var response = project(new(balance, earned, statuses, cleared), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    internal static FriendPointStatus Status(long peer, long owner, FriendPointGift[] gifts, long dayEnding) => new(peer,
        gifts.Any(row => row.SenderId == owner && row.RecipientId == peer && row.DayEnding == dayEnding) ? dayEnding : 0,
        gifts.Where(row => row.SenderId == peer && row.RecipientId == owner).Sum(row => (long)row.Amount - row.Received));
}
