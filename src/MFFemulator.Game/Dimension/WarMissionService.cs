using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record WarMissionRewards(IReadOnlyList<WarReward> Rewards, IReadOnlyList<AccountItem> Items);
public sealed record DimensionRewardClaim(WarMissionRewards Rewards, bool EpicProgressChanged, bool Mailed,
    int FuturePassPoints = 0);

public sealed class WarMissionService(IHeroGrowthAccountStore accounts, WarContent content,
    RewardInventory inventory, MailboxService mailbox, JsonObject initialDimension, EpicQuestActivities activities,
    FuturePassService? futurePass = null)
{
    private const string DimensionState = "fInfo";
    private const string DimensionWindow = "dimensionContributionWindow";
    private const string DimensionRerollWindow = "dimensionRerollWindow";

    public int DimensionMaxClearDifficulty(Account account) =>
        StoryClearProgress.Project(account)["stageClearInfo"]!.AsArray().OfType<JsonObject>()
            .Where(row => (int?)row["cc"] > 0)
            .Select(row => content.DimensionStages.GetValueOrDefault((int)row["id"]!)?.Difficulty ?? 0)
            .DefaultIfEmpty(0).Max();

    public JsonObject DimensionInfo(Account account, long now)
    {
        var state = AccountProgressFragments.Read(account, DimensionState)?.AsObject()
                    ?? initialDimension.DeepClone().AsObject();
        if ((long?)AccountProgressFragments.Read(account, DimensionWindow) is { } end && now >= end)
        {
            state["accScore"] = 0;
            state["dailyRewardCount"] = 0;
            state["nextRewardMissioID"] = DimensionInitialMission(account, state);
        }
        if ((long?)AccountProgressFragments.Read(account, DimensionRerollWindow) is { } rerollEnd && now >= rerollEnd)
            state["changeHeroCnt"] = 0;
        return state;
    }

    internal void AddDimensionScore(Account account, int contribution, long now)
    {
        if (contribution == 0) return;
        var state = DimensionInfo(account, now);
        state["accScore"] = checked(((int?)state["accScore"] ?? 0) + contribution);
        SaveDimension(account, state, now);
    }

    internal WarReward? RollDimensionTarget(Account account, DimensionStage stage, long now, Func<int, int> draw)
    {
        const string key = "dimensionTargetWindow";
        var end = ShopService.ResetDay(now);
        var saved = AccountProgressFragments.Read(account, key);
        var attempts = (long?)saved?["end"] == end ? (int?)saved?["attempts"] ?? 0 : 0;
        if (attempts >= content.DimensionTargetAttempts) return null;
        AccountProgressFragments.Save(account, key, new JsonObject { ["end"] = end, ["attempts"] = attempts + 1 });
        if (draw(100) >= content.DimensionTargetDropPercent) return null;

        var targets = DimensionInfo(account, now)["rewardHeroList"]!.AsArray().OfType<JsonObject>()
            .Select(entry => entry[stage.HeroGroup.ToString(System.Globalization.CultureInfo.InvariantCulture)])
            .OfType<JsonArray>().SelectMany(array => array.OfType<JsonObject>()).Where(row => (int?)row["rt"] == 100)
            .Select(row => (int)row["rv"]!).Distinct().Where(id => inventory.CanGrantFixed(100, id)).ToArray();
        return targets.Length == 0 ? null : new WarReward(100, targets[draw(targets.Length)], 2 + draw(2));
    }

    public Task<JsonObject?> ClaimDimensionAsync(AccountSession session, bool all, string? fingerprint,
        Func<Account, DimensionRewardClaim, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : "dimension:GetFarmingMissionReward:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } saved)
                return FuturePassService.ReplaySettlement(JsonNode.Parse(saved.ValueJson)!.AsObject());
            var state = DimensionInfo(account, now);
            var available = (int?)state["accScore"] ?? 0;
            var id = (int?)state["nextRewardMissioID"] ?? 0;
            var claimed = 0;
            var mailed = false;
            var rewards = new List<WarReward>();
            var items = new Dictionary<long, AccountItem>();
            while (content.DimensionMissions.TryGetValue(id, out var mission) &&
                   mission.RequiredScore > 0 && available >= mission.RequiredScore &&
                   CanClaimDimensionReward(mission.Reward))
            {
                available -= mission.RequiredScore;
                id = mission.Next;
                claimed++;
                var reward = mission.Reward;
                rewards.Add(reward);
                if (reward.Type == 300)
                {
                    for (var index = 0; index < reward.Quantity; index++)
                        mailbox.QueueRandom(account, 1, now, int.MaxValue, reward.Value);
                    mailed = true;
                }
                else
                    foreach (var item in Grant(account, reward)) items[item.InstanceId] = item;
                if (!all) break;
            }
            if (rewards.Count == 0) return null;
            state["accScore"] = available;
            state["nextRewardMissioID"] = id;
            state["dailyRewardCount"] = checked(((int?)state["dailyRewardCount"] ?? 0) + claimed);
            SaveDimension(account, state, now);
            DailyAchievementEvents.Record(account, DailyAchievementActivity.DimensionRewardClaimed, claimed);
            var epicChanged = EpicQuestService.RecordDimensionRewards(account, content, claimed);
            var passPoints = futurePass?.RecordActivity(account, 6, now, claimed) ?? 0;
            var response = respond(account, new(new(rewards, items.Values.ToArray()), epicChanged, mailed, passPoints), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    private bool CanClaimDimensionReward(WarReward reward) => reward.Type == 300
        ? reward.Quantity > 0 && mailbox.SupportsShopReward(new(300, reward.Value, 1))
        : CanGrant(reward);

    public Task<JsonObject?> ChangeDimensionHeroesAsync(AccountSession session, string? fingerprint,
        Func<Account, long, bool, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : "dimension:heroes:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            var state = DimensionInfo(account, now);
            var count = (int?)state["changeHeroCnt"] ?? 0;
            var usesGold = count < content.DimensionGoldRefreshes;
            var price = usesGold
                ? content.DimensionHeroChangePrice + (long)count * content.DimensionHeroChangeIncrease
                : content.DimensionCashPrice + (long)(count - content.DimensionGoldRefreshes) * content.DimensionCashIncrease;
            if (usesGold && account.Balances.Single(balance => balance.Resource == "gcoin").Amount < price ||
                !usesGold && !CurrencyChanges.TrySpendCrystals(account, price)) return null;
            var selections = content.DimensionHeroPicks.ToDictionary(group => group.Key, group =>
            {
                var roll = RandomNumberGenerator.GetInt32(1_000_000);
                return group.First(row => (roll -= row.Weight) < 0);
            });
            foreach (var row in state["rewardHeroList"]!.AsArray().OfType<JsonObject>()
                         .SelectMany(group => group.SelectMany(entry => entry.Value!.AsArray().OfType<JsonObject>())))
            {
                if (!selections.TryGetValue((int)row["rhs"]!, out var selection)) continue;
                row["rt"] = selection.Type;
                row["rv"] = selection.Value;
            }
            if (usesGold) CurrencyChanges.Spend(account, "gcoin", price);
            state["changeHeroCnt"] = checked(count + 1);
            SaveDimension(account, state, now);
            AccountProgressFragments.Save(account, DimensionRerollWindow, JsonValue.Create(ShopService.ResetDay(now))!);
            // The common client response reader consumes eqInfo before the popup callback.
            // Apply once before taking the replay snapshot, in the same transaction.
            var response = respond(account, now, activities.Apply(account));
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    private int DimensionInitialMission(Account account, JsonObject state)
    {
        var previous = content.DimensionMissions.GetValueOrDefault((int?)state["nextRewardMissioID"] ?? 0);
        var level = (int?)AccountProgressFragments.Read(account, "accountInfo")?["sLv"] ?? 0;
        return content.DimensionMissions.Values.Where(mission => mission.Group == previous?.Group &&
                mission.AgentLevel <= level && mission.Kind == 1)
            .OrderByDescending(mission => mission.AgentLevel).ThenBy(mission => mission.Id)
            .FirstOrDefault()?.Id ?? (int)initialDimension["nextRewardMissioID"]!;
    }

    private static void SaveDimension(Account account, JsonObject state, long now)
    {
        AccountProgressFragments.Save(account, DimensionState, state);
        AccountProgressFragments.Save(account, DimensionWindow, JsonValue.Create(ShopService.ResetDay(now))!);
    }

    internal bool CanGrant(WarReward reward) =>
        reward.Quantity > 0 && (reward.Type == 6 || inventory.CanGrantFixed(reward.Type, reward.Value));

    internal bool CanResolve(WarReward reward) => reward.Type == 300
        ? inventory.CanResolve(new ShopReward(reward.Type, reward.Value, reward.Quantity))
        : CanGrant(reward);

    internal IEnumerable<WarReward> Resolve(WarReward reward)
    {
        if (reward.Type != 300)
        {
            yield return reward;
            yield break;
        }
        foreach (var result in inventory.Resolve(new ShopReward(reward.Type, reward.Value, reward.Quantity), 1,
                     RandomNumberGenerator.GetInt32))
            yield return new(result.Type, result.Value, result.Quantity);
    }

    internal IReadOnlyList<AccountItem> Grant(Account account, WarReward reward)
    {
        if (reward.Type != 6) return inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity);
        var profile = AccountProgressFragments.Read(account, "accountInfo")!.AsObject();
        profile["chaoticStone"] = checked((long)profile["chaoticStone"]! + reward.Quantity);
        AccountProgressFragments.Save(account, "accountInfo", profile);
        return [];
    }
}
