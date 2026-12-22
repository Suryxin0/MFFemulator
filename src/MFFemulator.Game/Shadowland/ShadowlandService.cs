using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Shadowland;

public enum ShadowlandMode { Regular, Infinite, Challenge }

public sealed record ShadowlandWin(int Floor, int Stage, int Step, IReadOnlyList<int> Heroes);
public sealed record ShadowlandOffer(int Floor, int Stage, int Changes);
public sealed record ShadowlandView(long Reset, int LastFloor, int Best, int PreviousFloor, int ChallengeFloor,
    IReadOnlyList<int> UsedHeroes, IReadOnlyList<int> ResetHeroes, int ResetCount,
    IReadOnlyList<ShadowlandWin> Wins, IReadOnlyList<ShadowlandWin> PreviousWins, ShadowlandOffer? Offer);
public sealed record ShadowlandStart(ShadowlandMode Mode, int Floor, int Stage, int Step,
    IReadOnlyList<int> Heroes, int AutoOrder = 0, long Ticket = 0, bool QuestEligible = false);
public sealed record ShadowlandStarted(int GameKey, int Floor, int Stage);
public sealed record ShadowlandFinished(ShadowlandMode Mode, ShadowlandView View, int Floor, int Stage,
    IReadOnlyList<WarReward> Rewards, IReadOnlyList<WarReward> FirstRewards, IReadOnlyList<AccountItem> Items,
    int MailCount, InventoryAmount? Ticket, int AliveHeroes = 0, WarReward? Tokens = null,
    int ExtraTokens = 0, WarReward? QuestReward = null, StageCollectionDrop? Collection = null, int FuturePassPoints = 0);
public sealed record ShadowlandSkipRow(int Floor, IReadOnlyList<WarReward> Rewards, int MailCount,
    WarReward? QuestReward, StageCollectionDrop? Collection);
public sealed record ShadowlandSkipped(ShadowlandView View, int Start, int RequestedEnd, InventoryAmount Ticket,
    IReadOnlyList<ShadowlandSkipRow> Floors, IReadOnlyList<AccountItem> Items);

public sealed class ShadowlandService(IStoryAccountStore battles, IAccountReceiptStore receipts, ShadowlandContent content,
    RewardInventory inventory, MailboxService mailbox, StageCollectionService collections, Func<int, int>? random = null,
    FuturePassService? futurePass = null)
{
    private const string Fragment = "shadowland";
    private const string RunField = "shadowlandRun";
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;

    public ShadowlandView View(Account account, long now) => View(Read(account, now));

    public ShadowlandFloor? RegularFloor(int floor) => content.Regular.GetValueOrDefault(floor);
    public bool InfiniteEnabled => content.InfiniteStages.Count != 0;

    // Every 12.4.1 and archived login/RenewData nwrt observed falls at Friday 01:00 UTC.
    public static long NextReset(long now)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(now);
        var friday = new DateTimeOffset(time.Date, TimeSpan.Zero).AddHours(1)
            .AddDays(((int)DayOfWeek.Friday - (int)time.DayOfWeek + 7) % 7);
        return (friday > time ? friday : friday.AddDays(7)).ToUnixTimeSeconds();
    }

    public Task<JsonObject?> StartAsync(AccountSession session, ShadowlandStart request, string? fingerprint,
        Func<Account, ShadowlandStarted, long, JsonObject> respond, CancellationToken token) =>
        battles.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, cancel) =>
        {
            var key = fingerprint is null ? null : $"shadowland:start:{request.Mode}:{fingerprint}";
            if (key is not null && await runs.FindStartAsync(key, cancel) is { } replay)
                return JsonNode.Parse(replay.ValueJson)!["start"]!.AsObject();
            var view = View(account, now);
            var stage = Stage(view, request.Mode, request.Floor, request.Stage);
            if (stage is null || request.Mode == ShadowlandMode.Regular && request.Step != stage.Step ||
                !OwnsHeroes(account, request.Heroes) ||
                request.Mode != ShadowlandMode.Challenge && request.Heroes.Any(view.UsedHeroes.Contains)) return null;
            if (request.Mode == ShadowlandMode.Regular && request.AutoOrder > 0 &&
                (FindTicket(account, request.Ticket)?.Quantity ?? 0) < stage.ClearTickets) return null;

            int gameKey;
            string runKey;
            do
            {
                gameKey = RandomNumberGenerator.GetInt32(1, int.MaxValue);
                runKey = gameKey.ToString(CultureInfo.InvariantCulture);
            }
            while (await runs.FindAsync(runKey, cancel) is not null);
            var response = respond(account, new(gameKey, request.Floor, request.Stage), now);
            var started = request with
            {
                Step = stage.Step,
                QuestEligible = request.Mode == ShadowlandMode.Regular && QualifiesForQuest(account, request.Heroes, stage),
            };
            runs.Add(new StoryRun
            {
                GameKey = runKey, StageId = request.Stage, ValueJson = new JsonObject
                {
                    [RunField] = JsonSerializer.SerializeToNode(started),
                    ["cycle"] = view.Reset, ["start"] = response.DeepClone(),
                }.ToJsonString(),
            }, key);
            return response;
        }, token);

    public Task<JsonObject?> FinishAsync(AccountSession session, ShadowlandMode mode, int? floor, int? stage,
        int? step, string gameKey, bool won, int aliveHeroes,
        Func<Account, ShadowlandFinished, long, JsonObject> respond, CancellationToken token) =>
        battles.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, cancel) =>
        {
            var run = await runs.FindAsync(gameKey, cancel);
            if (run is null || JsonNode.Parse(run.ValueJson) is not JsonObject saved ||
                saved[RunField]?.Deserialize<ShadowlandStart>() is not { } start || start.Mode != mode ||
                floor is int requestedFloor && requestedFloor != start.Floor ||
                stage is int requestedStage && requestedStage != start.Stage ||
                step is int requestedStep && requestedStep != start.Step) return null;
            if (saved["finish"] is JsonObject prior) return FuturePassService.ReplaySettlement(prior);
            var state = Read(account, now);
            var view = View(state);
            if (mode != ShadowlandMode.Challenge && (long?)saved["cycle"] != view.Reset) return null;

            var definition = Stage(view, start.Mode, start.Floor, start.Stage);
            var rewards = new List<WarReward>();
            var updated = new Dictionary<long, AccountItem>();
            IReadOnlyList<WarReward> first = [];
            var mailed = 0;
            WarReward? tokens = null;
            WarReward? questReward = null;
            var extraTokens = 0;
            var firstClear = start.Floor > view.Best;
            var futurePassPoints = 0;
            InventoryAmount? ticketUse = null;
            if (won && definition is not null)
            {
                if (mode == ShadowlandMode.Challenge)
                {
                    state["challenge"] = start.Floor;
                    rewards.AddRange(definition.Rewards);
                }
                else
                {
                    if (start.Heroes.Any(view.UsedHeroes.Contains)) return null;
                    RecordWin(state, view, new ShadowlandWin(start.Floor, start.Stage, start.Step, start.Heroes));
                    AchievementEvent.Record(account, AchievementActivity.ClearShadowland, start.Floor);
                    if (mode == ShadowlandMode.Regular)
                    {
                        if (start.AutoOrder > 0 && definition.ClearTickets > 0)
                        {
                            var ticket = FindTicket(account, start.Ticket);
                            if (ticket is null || ticket.Quantity < definition.ClearTickets) return null;
                            ticketUse = InventoryChanges.Consume(account, ticket, definition.ClearTickets);
                        }
                        questReward = DrawQuestReward(start.QuestEligible);
                        rewards.AddRange(RegularRewards(account, definition, now, questReward));
                        if (firstClear && content.Regular[start.Floor].FirstReward is { } firstReward) first = [firstReward];
                        futurePassPoints = futurePass?.RecordStage(account, definition.Type, now) ?? 0;
                    }
                    else
                    {
                        var quantity = checked(aliveHeroes * content.InfiniteTokenPerSurvivor);
                        if (quantity > 0)
                        {
                            tokens = new WarReward(100, content.TokenItem, quantity);
                            if (ActiveTokenBenefit(account, now) is { } benefit)
                                extraTokens = checked((int)((long)quantity * benefit.InfinitePercent / 100));
                        }
                        if (firstClear && content.InfiniteFirstRewards.TryGetValue(start.Floor - content.LastRegularFloor,
                            out var infiniteRewards)) first = infiniteRewards;
                        state.Remove("infiniteOffer");
                    }
                }
                foreach (var reward in rewards) Grant(account, reward, now, updated, ref mailed);
                foreach (var reward in first) Grant(account, reward, now, updated, ref mailed);
                if (tokens is not null) Grant(account, tokens with { Quantity = checked(tokens.Quantity + extraTokens) }, now, updated, ref mailed);
                AccountProgressFragments.Save(account, Fragment, state);
                view = View(state);
            }

            if (ticketUse is { } paid && FindTicket(account, paid.InstanceId) is { } currentTicket)
                ticketUse = paid with { Quantity = currentTicket.Quantity };
            var collection = won && definition is not null && mode != ShadowlandMode.Challenge
                ? collections.RollClear(account, definition.Id, definition.Type, now) : null;
            var result = respond(account, new(mode, view, start.Floor, start.Stage, rewards, first, updated.Values.ToArray(),
                mailed, ticketUse, aliveHeroes, tokens, extraTokens, questReward, collection, futurePassPoints), now);
            saved["finish"] = result.DeepClone();
            run.ValueJson = saved.ToJsonString();
            return result;
        }, token);

    public Task<JsonObject?> SkipAsync(AccountSession session, int start, int end, long serial, string? fingerprint,
        Func<Account, ShadowlandSkipped, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, "skip", fingerprint, (account, now) =>
        {
            var state = Read(account, now);
            var view = View(state);
            var ticket = FindTicket(account, serial);
            if (start != view.LastFloor + 1 || end < start || end > content.SkipLastFloor || ticket is null) return null;
            var previousByFloor = view.PreviousWins.ToDictionary(win => win.Floor);
            var projected = new List<ShadowlandSkipRow>();
            var items = new Dictionary<long, AccountItem>();
            long spend = 0;
            for (var floor = start; floor <= end; floor++)
            {
                if (!previousByFloor.TryGetValue(floor, out var oldWin) || !OwnsHeroes(account, oldWin.Heroes) ||
                    oldWin.Heroes.Any(view.UsedHeroes.Contains)) break;
                var stage = Stage(view, ShadowlandMode.Regular, floor, oldWin.Stage);
                if (stage is null || ticket.Quantity - spend < stage.ClearTickets) break;

                spend += stage.ClearTickets;
                var mailed = 0;
                var questReward = DrawQuestReward(QualifiesForQuest(account, oldWin.Heroes, stage));
                var rewards = RegularRewards(account, stage, now, questReward).ToArray();
                foreach (var reward in rewards) Grant(account, reward, now, items, ref mailed);
                RecordWin(state, view, oldWin);
                AchievementEvent.Record(account, AchievementActivity.ClearShadowland, oldWin.Floor);
                view = View(state);
                projected.Add(new(floor, rewards, mailed, questReward, collections.RollClear(account, stage.Id, stage.Type, now)));
            }
            var paid = spend > 0 ? InventoryChanges.Consume(account, ticket, spend) : new InventoryAmount(serial, ticket.Quantity);
            if (projected.Count > 0) AccountProgressFragments.Save(account, Fragment, state);
            return respond(account, new(view, start, end, paid, projected, items.Values.ToArray()), now);
        }, token);

    public Task<JsonObject?> ResetHeroesAsync(AccountSession session, IReadOnlyList<int> heroes, string? fingerprint,
        Func<Account, ShadowlandView, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, "reset-heroes", fingerprint, (account, now) =>
        {
            var state = Read(account, now);
            var view = View(state);
            var vip = (int?)AccountProgressFragments.Read(account, "vip")?["level"] ?? 0;
            var groups = OwnedGroups(account, heroes);
            if (groups.Length == 0 || groups.Length != heroes.Distinct().Count() || groups.Any(hero =>
                !view.UsedHeroes.Contains(hero) || view.ResetHeroes.Contains(hero)) ||
                groups.Length > content.VipResetAllowances.GetValueOrDefault(vip) - view.ResetCount) return null;

            state["used"] = JsonSerializer.SerializeToNode(view.UsedHeroes.Except(groups).ToArray());
            state["resetHeroes"] = JsonSerializer.SerializeToNode(view.ResetHeroes.Concat(groups).Distinct().Order().ToArray());
            state["resetCount"] = checked(view.ResetCount + groups.Length);
            AccountProgressFragments.Save(account, Fragment, state);
            return respond(account, View(state), now);
        }, token);

    public Task<JsonObject?> OfferAsync(AccountSession session, int floor, bool change, string? fingerprint,
        Func<Account, ShadowlandView, ShadowlandOffer, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, change ? "change-infinite-stage" : "get-infinite-stage", change ? fingerprint : null, (account, now) =>
        {
            var state = Read(account, now);
            var view = View(state);
            if (!InfiniteEnabled || floor <= content.LastRegularFloor || floor != view.LastFloor + 1) return null;
            if (!change && view.Offer is { } active) return respond(account, view, active, now);
            if (change && view.Offer is null) return null;

            var candidates = content.InfiniteStages.Keys.Where(stage => stage != view.Offer?.Stage).Order().ToArray();
            if (candidates.Length == 0) return null;
            var changes = view.Offer?.Changes ?? 0;
            if (change)
            {
                CurrencyChanges.Spend(account, "gcoin", content.InfiniteChangePrice + (long)content.InfiniteChangeIncrease * changes);
                changes = checked(changes + 1);
            }
            var stage = content.InfiniteStageWeights is { } weights
                ? WeightedRewardChoice.Pick(candidates, id => weights[id], draw)
                : candidates[draw(candidates.Length)];
            var offer = new ShadowlandOffer(floor, stage, changes);
            state["infiniteOffer"] = JsonSerializer.SerializeToNode(offer);
            AccountProgressFragments.Save(account, Fragment, state);
            return respond(account, View(state), offer, now);
        }, token);

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string? fingerprint,
        Func<Account, long, JsonObject?> execute, CancellationToken token) =>
        receipts.ExecuteGrowthAsync<JsonObject>(session, async (account, receiptsStore, now, cancel) =>
        {
            var key = fingerprint is null ? null : $"shadowland:{operation}:{fingerprint}";
            if (key is not null && await receiptsStore.FindAsync(key, cancel) is { } recorded)
                return JsonNode.Parse(recorded.ValueJson)!.AsObject();
            if (execute(account, now) is not { } result) return null;
            if (key is not null) receiptsStore.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, token);

    private ShadowlandStage? Stage(ShadowlandView view, ShadowlandMode mode, int floor, int stage) => mode switch
    {
        ShadowlandMode.Regular when floor == view.LastFloor + 1 =>
            content.Regular.GetValueOrDefault(floor)?.Stages.SingleOrDefault(row => row.Id == stage),
        ShadowlandMode.Infinite when view.Offer is { } offer && floor == offer.Floor && stage == offer.Stage =>
            content.InfiniteStages.GetValueOrDefault(stage),
        ShadowlandMode.Challenge when floor == view.ChallengeFloor + 1 && view.Best >= content.ChallengeUnlockFloor =>
            content.Challenge.GetValueOrDefault(floor)?.Stages.SingleOrDefault(row => row.Id == stage),
        _ => null,
    };

    private void Grant(Account account, WarReward reward, long now, Dictionary<long, AccountItem> items, ref int mailed)
    {
        if (reward.Type is 300 or 307)
        {
            for (var index = 0; index < reward.Quantity; index++)
            {
                if (reward.Type == 300) mailbox.QueueRandom(account, 1, now, int.MaxValue, reward.Value);
                else mailbox.QueueItemSelector(account, 1, now, int.MaxValue, reward.Value);
                mailed++;
            }
            return;
        }
        foreach (var changed in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
            items[changed.InstanceId] = changed;
    }

    private ShadowlandTokenBenefit? ActiveTokenBenefit(Account account, long now) =>
        content.TokenBenefit is { } benefit && WarPaidEntitlement.OwnsAbility(account, benefit.Ability, now) ? benefit : null;

    private IEnumerable<WarReward> RegularRewards(Account account, ShadowlandStage stage, long now, WarReward? questReward)
    {
        if (questReward is not null) yield return questReward;
        var extraTokens = ActiveTokenBenefit(account, now)?.RegularExtra ?? 0;
        foreach (var reward in stage.Rewards)
            yield return reward.Type == 100 && reward.Value == content.TokenItem && extraTokens > 0
                ? reward with { Quantity = checked(reward.Quantity + extraTokens) } : reward;
    }

    private WarReward? DrawQuestReward(bool qualifies) => qualifies && content.Quest is { } quest
        ? WeightedRewardChoice.Pick(quest.Candidates, content.QuestWeights, draw) : null;

    private bool QualifiesForQuest(Account account, IReadOnlyList<int> heroes, ShadowlandStage stage)
    {
        if (content.Quest is not { } quest || !quest.StageTypes.Contains(stage.Type)) return false;
        return account.Characters.Select(hero => JsonNode.Parse(hero.DetailsJson)!)
            .Where(hero => (int?)hero["grade"] >= quest.MinimumGrade)
            .Select(hero => (int?)hero["gid"]).OfType<int>().Distinct().Count(heroes.Contains) >= quest.RequiredHeroes;
    }

    private static bool OwnsHeroes(Account account, IReadOnlyList<int> heroes)
    {
        if (heroes.Count == 0) return false;
        var owned = account.Characters.Select(hero => (int?)JsonNode.Parse(hero.DetailsJson)?["gid"]).ToHashSet();
        return heroes.All(hero => owned.Contains(hero));
    }

    private static int[] OwnedGroups(Account account, IReadOnlyList<int> heroes)
    {
        var owned = account.Characters.Select(hero =>
            (hero.CharacterId, Group: (int?)JsonNode.Parse(hero.DetailsJson)?["gid"])).Where(hero => hero.Group is > 0);
        return owned.Where(hero => (hero.CharacterId <= int.MaxValue && heroes.Contains((int)hero.CharacterId)) ||
            heroes.Contains(hero.Group!.Value)).Select(hero => hero.Group!.Value).Distinct().ToArray();
    }

    private static AccountItem? FindTicket(Account account, long serial) =>
        account.Items.SingleOrDefault(row => row.InstanceId == serial && row.ItemType == 301);

    private static void RecordWin(JsonObject state, ShadowlandView view, ShadowlandWin win)
    {
        state["lastFloor"] = win.Floor;
        state["best"] = Math.Max(view.Best, win.Floor);
        state["used"] = JsonSerializer.SerializeToNode(view.UsedHeroes.Concat(win.Heroes).Distinct().Order().ToArray());
        state["wins"]!.AsArray().Add(JsonSerializer.SerializeToNode(win));
    }

    private static JsonObject Read(Account account, long now)
    {
        var reset = NextReset(now);
        if (AccountProgressFragments.Read(account, Fragment) is not JsonObject state)
        {
            var legacy = AccountProgressFragments.Read(account, "stagePlayInfo");
            var sameSeason = (long?)legacy?["nwrt"] == reset;
            var last = sameSeason ? (int?)legacy?["slcf"] ?? 0 : 0;
            return new JsonObject
            {
                ["reset"] = reset, ["lastFloor"] = last, ["best"] = Math.Max(last, (int?)legacy?["slhfc"] ?? 0),
                ["previousFloor"] = (int?)legacy?["slplfc"] ?? 0, ["challenge"] = (int?)legacy?["challengeFloor"] ?? 0,
                ["used"] = sameSeason && legacy?["suhl"] is JsonArray used ? used.DeepClone() : new JsonArray(),
                ["wins"] = new JsonArray(), ["previousWins"] = new JsonArray(),
            };
        }
        if ((long?)state["reset"] != reset)
        {
            var immediatePrior = (long?)state["reset"] == reset - 7 * 24 * 60 * 60;
            state["previousWins"] = immediatePrior ? state["wins"]!.DeepClone() : new JsonArray();
            state["previousFloor"] = immediatePrior ? (int?)state["lastFloor"] ?? 0 : 0;
            state["reset"] = reset;
            state["lastFloor"] = 0;
            state["wins"] = new JsonArray();
            state["used"] = new JsonArray();
            state["resetHeroes"] = new JsonArray();
            state["resetCount"] = 0;
            state.Remove("infiniteOffer");
        }
        return state;
    }

    private static ShadowlandView View(JsonObject state) => new((long)state["reset"]!, (int?)state["lastFloor"] ?? 0,
        (int?)state["best"] ?? 0, (int?)state["previousFloor"] ?? 0, (int?)state["challenge"] ?? 0,
        state["used"]?.Deserialize<int[]>() ?? [], state["resetHeroes"]?.Deserialize<int[]>() ?? [],
        (int?)state["resetCount"] ?? 0, state["wins"]?.Deserialize<ShadowlandWin[]>() ?? [],
        state["previousWins"]?.Deserialize<ShadowlandWin[]>() ?? [], state["infiniteOffer"]?.Deserialize<ShadowlandOffer>());
}
