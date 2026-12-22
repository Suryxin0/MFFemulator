using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record HiddenStoryOpening(JsonObject Room, JsonObject Overview, IReadOnlyList<InventoryAmount> Used);
public sealed record HiddenStoryStart(int GameKey, WarStage Stage, int TeamSize);
public sealed record HiddenStoryFinish(JsonObject Room, JsonObject Overview, WarMissionRewards Drops,
    WarMissionRewards First, bool Mailed, long? ClearTicketsLeft, StageCollectionDrop? Collection,
    ShieldBattleExperience? Shield = null, int FuturePassPoints = 0);

public sealed class HiddenStoryService(IStoryAccountStore battles, IHeroGrowthAccountStore accounts, WarContent war,
    RewardInventory inventory, MailboxService mailbox, EpicQuestService epic, StageCollectionService collection, Func<int, int>? random = null,
    ShieldProgression? shield = null, FuturePassService? futurePass = null)
{
    private const string State = "hiddenStoryState";
    private const string Highest = "hiddenStoryHighestStep";
    private readonly HiddenStoryContent content = war.HiddenStory;
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;

    public JsonObject Overview(Account account, long now)
    {
        var state = Read(account, now);
        var day = Day(now);
        var highest = AccountProgressFragments.Read(account, Highest)?.AsObject();
        var room = state["room"] as JsonObject;
        return new JsonObject
        {
            ["storyHiddenGroup"] = day.Group,
            ["storyHiddenOpenYN"] = 1,
            ["remainOpenCnt"] = day.OpenLimit - ((int?)state["opened"] ?? 0),
            ["remainJoinCnt"] = day.JoinLimit - ((int?)state["joined"] ?? 0),
            ["pointClearCnt"] = (int?)state["completed"] ?? 0,
            ["dailyPointReward"] = (int?)state["claimed"] ?? 0,
            ["highestStepList"] = new JsonArray(highest?.Select(entry => (JsonNode)new JsonObject
            {
                ["chapter"] = int.Parse(entry.Key, CultureInfo.InvariantCulture), ["highestStep"] = (int)entry.Value!,
            }).ToArray() ?? []),
            ["storyHiddenList"] = new JsonArray((long?)room?["hdEndTime"] > now ? [room!.DeepClone()] : []),
        };
    }

    public Task<JsonObject?> OpenAsync(AccountSession session, int grade, string? fingerprint,
        Func<Account, HiddenStoryOpening, long, JsonObject> respond, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "open", fingerprint, (account, now) =>
        {
            var day = Day(now);
            var state = Read(account, now);
            var opened = (int?)state["opened"] ?? 0;
            if (opened >= day.OpenLimit || (long?)state["room"]?["hdEndTime"] > now ||
                !Unlocked(account) || !content.Dungeons.TryGetValue((day.Dungeon, grade), out var dungeon) ||
                !content.OpeningPrices.TryGetValue(grade, out var price)) return null;
            var used = new List<InventoryAmount>();
            if (price.Quantity > 0)
            {
                var stacks = account.Items.Where(row => row.ItemId == price.Value).OrderBy(row => row.InstanceId).ToArray();
                if (price.Type != 100 || stacks.Sum(row => row.Quantity) < price.Quantity) return null;
                long remaining = price.Quantity;
                foreach (var stack in stacks)
                {
                    var take = Math.Min(remaining, stack.Quantity);
                    used.Add(InventoryChanges.Consume(account, stack, take));
                    remaining -= take;
                    if (remaining == 0) break;
                }
            }
            var profile = AccountProgressFragments.Read(account, "accountInfo");
            var host = new JsonObject
            {
                ["nick"] = PlayerProfile.EncodedNickname(account),
                ["repHeroId"] = profile?["repHeroId"]?.DeepClone() ?? JsonValue.Create(0),
                ["repIconId"] = profile?["repIconId"]?.DeepClone() ?? JsonValue.Create(0),
                ["allianceName"] = "", ["allianceID"] = 0,
            };
            var room = new JsonObject
            {
                ["hdHash"] = Guid.NewGuid().ToString("N"), ["hdID"] = dungeon.Id,
                ["hdPoint"] = 0, ["hdUserCnt"] = 1, ["progress"] = 1,
                ["hdEndTime"] = now + dungeon.Duration, ["hostInfo"] = host,
                ["myInfo"] = new JsonObject { ["point"] = 0, ["clearCnt"] = 0 },
            };
            state["opened"] = opened + 1;
            state["room"] = room;
            AccountProgressFragments.Save(account, State, state);
            return respond(account, new(room.DeepClone().AsObject(), Overview(account, now), used), now);
        }, cancellationToken);

    public JsonObject? Room(Account account, string id, long now) =>
        Read(account, now)["room"] is JsonObject room && (string?)room["hdHash"] == id &&
            (long?)room["hdEndTime"] > now ? room.DeepClone().AsObject() : null;

    public Task<JsonObject?> StartAsync(AccountSession session, string id, int stageId, IReadOnlyList<int> heroes,
        string? fingerprint, Func<Account, HiddenStoryStart, long, JsonObject> respond, CancellationToken cancellationToken,
        int autoRun = 0, long clearTicketSerial = 0) =>
        battles.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, token) =>
        {
            var key = fingerprint is null ? null : "hidden-story:start:" + fingerprint;
            if (key is not null && await runs.FindStartAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!["start"]!.AsObject();
            if (Room(account, id, now) is not { } room || !war.Stages.TryGetValue(stageId, out var stage) ||
                stage.Type != 61 || !content.Dungeons.TryGetValue((stage.Chapter, (int)room["hdID"]! % 100), out var dungeon) ||
                dungeon.Id != (int)room["hdID"]! ||
                (int?)room["myInfo"]?["clearCnt"] >= dungeon.ClearLimit ||
                account.Balances.Single(row => row.Resource == "ge").Amount < stage.EnergyCost) return null;
            var chapter = stage.Chapter.ToString(CultureInfo.InvariantCulture);
            var highest = (int?)AccountProgressFragments.Read(account, Highest)?[chapter] ?? 0;
            if (stage.Step > highest + 1 || heroes.Count == 0 ||
                heroes.Except(account.Characters.Select(row => (int)JsonNode.Parse(row.DetailsJson)!["gid"]!)).Any()) return null;
            if (autoRun > 1 && stage.ClearTickets > 0)
            {
                var ticket = account.Items.SingleOrDefault(row => row.InstanceId == clearTicketSerial && row.ItemType == 301);
                if (ticket is null || ticket.Quantity < stage.ClearTickets) return null;
                InventoryChanges.Consume(account, ticket, stage.ClearTickets);
            }
            CurrencyChanges.Spend(account, "ge", stage.EnergyCost);
            epic.RecordEnergySpend(account, stage.EnergyCost);
            int gameKey;
            do { gameKey = RandomNumberGenerator.GetInt32(1, int.MaxValue); }
            while (await runs.FindAsync(gameKey.ToString(CultureInfo.InvariantCulture), token) is not null);
            var response = respond(account, new(gameKey, stage, heroes.Count), now);
            var saved = new JsonObject { ["hiddenRoom"] = id, ["start"] = response.DeepClone(), ["spentEnergyAmount"] = stage.EnergyCost };
            if (autoRun > 0) saved["autoClearTicketSerial"] = clearTicketSerial;
            runs.Add(new StoryRun { GameKey = gameKey.ToString(CultureInfo.InvariantCulture), StageId = stageId,
                ValueJson = saved.ToJsonString() }, key);
            return response;
        }, cancellationToken);

    public Task<JsonObject?> FinishAsync(AccountSession session, string id, int stageId, string gameKey, bool cleared,
        Func<Account, HiddenStoryFinish, long, JsonObject> respond, CancellationToken cancellationToken) =>
        battles.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, token) =>
        {
            var run = await runs.FindAsync(gameKey, token);
            if (run is null || run.StageId != stageId) return null;
            var saved = JsonNode.Parse(run.ValueJson)!.AsObject();
            if ((string?)saved["hiddenRoom"] != id) return null;
            if (saved["finish"] is JsonObject previous) return FuturePassService.ReplaySettlement(previous);
            var state = Read(account, now);
            if (state["room"] is not JsonObject room || (string?)room["hdHash"] != id ||
                !war.Stages.TryGetValue(stageId, out var stage) ||
                !content.Dungeons.TryGetValue((stage.Chapter, (int)room["hdID"]! % 100), out var dungeon)) return null;
            var drops = new List<WarReward>();
            var first = new List<WarReward>();
            var mailed = false;
            var futurePassPoints = 0;
            if (cleared)
            {
                var mine = room["myInfo"]!.AsObject();
                if ((int)mine["clearCnt"]! >= dungeon.ClearLimit) return null;
                mine["clearCnt"] = (int)mine["clearCnt"]! + 1;
                var added = war.Scores.GetValueOrDefault(stage.Id * 10 + 3)?.Points ?? 0;
                var prior = (int)room["hdPoint"]!;
                var total = Math.Min(dungeon.PointTarget, prior + added);
                room["hdPoint"] = total;
                mine["point"] = total;
                var best = AccountProgressFragments.Read(account, Highest)?.AsObject() ?? new JsonObject();
                var chapter = stage.Chapter.ToString(CultureInfo.InvariantCulture);
                if (stage.Step > ((int?)best[chapter] ?? 0))
                {
                    first.AddRange(content.FirstRewards[(stage.Chapter, stage.Step)]);
                    best[chapter] = stage.Step;
                    AccountProgressFragments.Save(account, Highest, best);
                }
                var candidates = content.ClearDrops[(dungeon.RewardGroup, 3, stage.Step)].Where(row =>
                    inventory.CanGrantFixed(row.Type, row.Item)).ToArray();
                if (candidates.Length > 0)
                {
                    var reward = WeightedRewardChoice.Pick(candidates, row => row.Weight, draw);
                    drops.Add(new(reward.Type, reward.Item, reward.Minimum + draw(reward.Maximum - reward.Minimum + 1)));
                }
                if (prior < dungeon.PointTarget && total == dungeon.PointTarget)
                {
                    state["completed"] = ((int?)state["completed"] ?? 0) + 1;
                    foreach (var reward in content.ClearDrops[(dungeon.RewardGroup, 1, 0)])
                    {
                        foreach (var item in Resolve(new(reward.Type, reward.Item, reward.Minimum)))
                            mailbox.QueueNormal(account, 1, now, int.MaxValue, new(item.Type, item.Value, item.Quantity));
                        mailed = true;
                    }
                }
                AccountProgressFragments.Save(account, State, state);
                futurePassPoints = futurePass?.RecordStage(account, stage.Type, now) ?? 0;
            }
            var awardedDrops = Grant(account, drops);
            var awardedFirst = Grant(account, first);
            long? clearTicketsLeft = (long?)saved["autoClearTicketSerial"] is { } serial
                ? account.Items.SingleOrDefault(row => row.InstanceId == serial && row.ItemType == 301)?.Quantity ?? 0
                : null;
            var result = respond(account, new(room.DeepClone().AsObject(), Overview(account, now),
                awardedDrops, awardedFirst, mailed, clearTicketsLeft, cleared ? collection.RollClear(account, stage.Id, stage.Type, now) : null,
                cleared && (long?)saved["spentEnergyAmount"] is long spent ? shield?.AwardBattle(account, spent, now) : null, futurePassPoints), now);
            saved["finish"] = result.DeepClone();
            run.ValueJson = saved.ToJsonString();
            return result;
        }, cancellationToken);

    public Task<JsonObject?> ClaimDailyAsync(AccountSession session, string? fingerprint,
        Func<Account, WarMissionRewards, JsonObject, long, JsonObject> respond, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "daily", fingerprint, (account, now) =>
        {
            var state = Read(account, now);
            var claimed = (int?)state["claimed"] ?? 0;
            var completed = (int?)state["completed"] ?? 0;
            if (completed <= claimed) return null;
            var group = Day(now).DailyRewardGroup;
            var awards = Enumerable.Range(claimed + 1, completed - claimed)
                .SelectMany(count => content.DailyRewards[(group, count)]).ToArray();
            if (awards.Length == 0) return null;
            state["claimed"] = completed;
            AccountProgressFragments.Save(account, State, state);
            return respond(account, Grant(account, awards), Overview(account, now), now);
        }, cancellationToken);

    private bool Unlocked(Account account) =>
        StoryClearProgress.HasCleared(StoryClearProgress.Project(account), content.UnlockStage);

    private HiddenStoryDay Day(long now)
    {
        var day = DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(TimeSpan.FromHours(9)).DayOfWeek;
        return content.Days[day == DayOfWeek.Sunday ? 7 : (int)day];
    }

    private static JsonObject Read(Account account, long now)
    {
        var end = ShopService.ResetDay(now);
        var state = AccountProgressFragments.Read(account, State)?.AsObject() ?? new JsonObject();
        if ((long?)state["end"] == end) return state;
        state["end"] = end;
        foreach (var key in new[] { "opened", "joined", "completed", "claimed" }) state.Remove(key);
        if ((long?)state["room"]?["hdEndTime"] <= now)
            state.Remove("room");
        return state;
    }

    private WarMissionRewards Grant(Account account, IEnumerable<WarReward> rewards)
    {
        var actual = rewards.SelectMany(Resolve).ToArray();
        var changes = actual.SelectMany(row => inventory.GrantFixed(account, row.Type, row.Value, row.Quantity))
            .DistinctBy(row => row.InstanceId).ToArray();
        return new(actual, changes);
    }

    private IEnumerable<WarReward> Resolve(WarReward reward)
    {
        if (reward.Type != 300)
        {
            yield return reward;
            yield break;
        }
        var pool = content.Draws[reward.Value];
        for (var index = 0; index < reward.Quantity; index++)
        {
            var roll = draw(1_000_000);
            var item = pool.First(row => (roll -= row.Weight) < 0);
            yield return new(item.Type, item.Value, item.Quantity);
        }
    }

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string? fingerprint,
        Func<Account, long, JsonObject?> run, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : $"hidden-story:{operation}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            if (run(account, now) is not { } result) return null;
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, cancellationToken);
}
