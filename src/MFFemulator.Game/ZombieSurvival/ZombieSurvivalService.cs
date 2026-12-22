using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.ZombieSurvival;

public sealed record ZombieStart(int Step, IReadOnlyList<int> Heroes, int AutoAttempt, long TicketSerial);
public sealed record ZombieFinish(string GameKey, int Step, int Alive, int Normal, int Large, int Elite);
public sealed record ZombieScore(int Step, int Score, int Base, int Survivors, int Normal, int Large, int Elite, int Kills,
    bool Top, int AutoAttempt, InventoryAmount? Ticket, ZombieObjectiveProgress[] Objectives);
public sealed record ZombieObjectiveProgress(int Id, int Count, int State);
public sealed record ZombieRankProfile(long Representative, int Icon, string Nickname);
public sealed record ZombieRank(int Rank, ZombieStanding Standing, ZombieRankProfile? Profile = null);
public sealed record ZombieRankDetail(ZombieStanding Season, int HistoricalStep, int HistoricalScore);
public sealed record ZombieInfo(ZombieSeason Season, int SkillLock, ZombieUpgrade[] Upgrades, ZombieRank? Rank,
    int HighestStep, (int Prize, int Rank)? PreviousAward, ZombieObjectiveProgress[] Objectives);
public sealed record ZombieClaim(int[] Ids, WarReward[] Rewards, AccountItem[] Items, ZombieObjectiveProgress[] Progress);

public sealed class ZombieSurvivalService(IZombieAccountStore accounts, ZombieRules rules, RewardInventory inventory,
    MailboxService mailbox)
{
    public Task<JsonObject?> StartAsync(AccountSession session, ZombieStart start, string? fingerprint,
        Func<Account, int, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteZombieAsync<JsonObject>(session, async (account, runs, _, _, now, token) =>
        {
            var key = fingerprint is null ? null : "zombie:start:" + fingerprint;
            if (key is not null && await runs.FindStartAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!["start"]!.AsObject();
            var season = ZombieSeason.At(now);
            if (!season.Playing || !rules.Difficulties.TryGetValue(start.Step, out var difficulty) ||
                !StoryClearProgress.HasCleared(StoryClearProgress.Project(account), rules.UnlockStage)) return null;
            var owned = account.Characters.Select(row => (int?)JsonNode.Parse(row.DetailsJson)!["gid"] ?? 0).ToHashSet();
            if (!start.Heroes.Any(hero => hero > 0) || start.Heroes.Where(hero => hero > 0).Except(owned).Any()) return null;
            if (start.AutoAttempt > 0)
            {
                var ticket = account.Items.SingleOrDefault(row => row.ItemType == 301 && row.InstanceId == start.TicketSerial);
                if (ticket is null || ticket.Quantity < rules.AutoTickets) return null;
                InventoryChanges.Consume(account, ticket, rules.AutoTickets);
            }

            int gameKey;
            string runId;
            do
            {
                gameKey = RandomNumberGenerator.GetInt32(1, int.MaxValue);
                runId = gameKey.ToString(CultureInfo.InvariantCulture);
            }
            while (await runs.FindAsync(runId, token) is not null);
            var response = respond(account, gameKey, now);
            var state = new JsonObject { ["zombieSeason"] = season.Key, ["start"] = response.DeepClone(),
                ["team"] = JsonSerializer.SerializeToNode(start.Heroes) };
            if (start.AutoAttempt > 0)
            {
                state["ticket"] = start.TicketSerial;
                state["autoAttempt"] = start.AutoAttempt;
            }
            runs.Add(new StoryRun { GameKey = runId, StageId = difficulty.Stage, ValueJson = state.ToJsonString() }, key);
            return response;
        }, cancellationToken);

    public Task<JsonObject?> FinishAsync(AccountSession session, ZombieFinish finish,
        Func<Account, ZombieScore, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteZombieAsync<JsonObject>(session, async (account, runs, _, standings, now, token) =>
        {
            if (!rules.Difficulties.TryGetValue(finish.Step, out var difficulty) ||
                await runs.FindAsync(finish.GameKey, token) is not { } run || run.StageId != difficulty.Stage) return null;
            var saved = JsonNode.Parse(run.ValueJson)!.AsObject();
            if ((long?)saved["zombieSeason"] is not { } key) return null;
            if (saved["finish"] is JsonObject replay) return replay.DeepClone().AsObject();
            var season = ZombieSeason.At(now);
            if (!season.Playing || key != season.Key) return null;

            var kills = checked(finish.Normal + finish.Large + finish.Elite);
            var basis = finish.Alive > 0 ? difficulty.Base : 0;
            var survive = finish.Alive > 0 ? checked(finish.Alive * difficulty.Survivors) : 0;
            var normal = finish.Alive > 0 ? checked(finish.Normal * difficulty.Normal) : 0;
            var large = finish.Alive > 0 ? checked(finish.Large * difficulty.Large) : 0;
            var elite = finish.Alive > 0 ? checked(finish.Elite * difficulty.Elite) : 0;
            var score = checked(basis + survive + normal + large + elite);
            var history = await standings.ReadAccountAsync(token);
            var top = score > 0 && history.All(entry => score > entry.Score);
            var row = history.SingleOrDefault(entry => entry.Season == season.Key);
            if (row is null)
            {
                row = new ZombieStanding { Season = season.Key, AccountId = account.Id, Generation = account.Generation };
                standings.Add(row);
            }
            row.Kills = checked(row.Kills + kills);
            if (finish.Alive > 0)
            {
                AchievementEvent.Record(account, AchievementActivity.ClearZombieSurvival, 1);
                row.Clears = checked(row.Clears + 1);
                if (finish.Alive >= 2) row.ClearsAtLeastTwo = checked(row.ClearsAtLeastTwo + 1);
                if (finish.Alive >= 3) row.ClearsAtLeastThree = checked(row.ClearsAtLeastThree + 1);
                row.TopStep = Math.Max(row.TopStep, finish.Step);
            }
            if (score > row.Score)
            {
                row.Score = score;
                row.ScoreStep = finish.Step;
                row.Team = new JsonArray(saved["team"]!.AsArray().Select(hero => (int)hero!).Where(hero => hero > 0)
                    .Select(hero => account.Characters.FirstOrDefault(character =>
                        (int?)JsonNode.Parse(character.DetailsJson)!["gid"] == hero))
                    .OfType<AccountCharacter>().Select(character =>
                    {
                        var details = JsonNode.Parse(character.DetailsJson)!;
                        return (JsonNode)new JsonObject { ["heroID"] = character.CharacterId, ["level"] = character.Level,
                            ["grade"] = details["grade"]?.DeepClone(), ["awakenLevel"] = details["aLv"]?.DeepClone() };
                    }).ToArray()).ToJsonString();
                row.ScoredAt = now;
                var profile = AccountProgressFragments.Read(account, "accountInfo");
                row.Nickname = PlayerProfile.EncodedNickname(account);
                row.Representative = (long?)profile?["repHeroId"] ?? 0;
            }
            InventoryAmount? ticket = (long?)saved["ticket"] is { } serial
                ? new(serial, account.Items.SingleOrDefault(item => item.InstanceId == serial && item.ItemType == 301)?.Quantity ?? 0)
                : null;
            var response = respond(account, new(finish.Step, score, basis, survive, normal, large, elite, kills, top,
                (int?)saved["autoAttempt"] ?? 0, ticket, Objectives(row)), now);
            saved["finish"] = response.DeepClone();
            run.ValueJson = saved.ToJsonString();
            return response;
        }, cancellationToken);

    public Task<JsonObject?> InfoAsync(AccountSession session, string? fingerprint,
        Func<Account, ZombieInfo, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteZombieAsync<JsonObject>(session, async (account, _, receipts, standings, now, token) =>
        {
            var key = fingerprint is null ? null : "zombie:season:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var season = ZombieSeason.At(now);
            var history = await standings.ReadAccountAsync(token);
            var current = history.SingleOrDefault(row => row.Season == season.Key);
            (int Prize, int Rank)? last = null;
            foreach (var closed in history.Where(row => row.Season < season.Key && row.Score > 0 && !row.RankRewardSettled)
                         .OrderBy(row => row.Season))
            {
                var rank = Rank(await standings.ReadSeasonAsync(closed.Season, token))
                    .FirstOrDefault(entry => entry.Standing.AccountId == account.Id && entry.Standing.Generation == account.Generation);
                var prize = rank is null ? null : rules.Prizes.SingleOrDefault(row => row.Minimum <= rank.Rank && rank.Rank <= row.Maximum);
                if (prize is not null)
                {
                    foreach (var reward in prize.Rewards)
                        mailbox.QueueGift(account, now, new(reward.Type, reward.Value, reward.Quantity));
                    last = (prize.Id, rank!.Rank);
                }
                closed.RankRewardSettled = true;
            }
            var ownRank = Rank(await standings.ReadSeasonAsync(season.Key, token))
                .FirstOrDefault(entry => entry.Standing.AccountId == account.Id && entry.Standing.Generation == account.Generation);
            var result = respond(account, new(season, rules.SkillLock(season), rules.SeasonUpgrades(season), ownRank,
                history.Select(row => row.TopStep).DefaultIfEmpty().Max(), last, Objectives(current)), now);
            // Persist the receipt only when it reports mail delivery and must be replayed after an interrupted response.
            if (key is not null && last is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, cancellationToken);

    public Task<JsonObject?> ClaimAsync(AccountSession session, string? fingerprint,
        Func<Account, ZombieClaim, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteZombieAsync<JsonObject>(session, async (account, _, receipts, standings, now, token) =>
        {
            var key = fingerprint is null ? null : "zombie:claim:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var season = ZombieSeason.At(now);
            var current = (await standings.ReadAccountAsync(token)).SingleOrDefault(row => row.Season == season.Key);
            var ids = Objectives(current).Where(row => row.State == 1).Select(row => row.Id).ToArray();
            var awards = rules.Objectives.Where(row => ids.Contains(row.Id)).SelectMany(row => row.Rewards).ToArray();
            var items = awards.SelectMany(row => inventory.GrantFixed(account, row.Type, row.Value, row.Quantity))
                .DistinctBy(row => row.InstanceId).ToArray();
            if (current is not null && ids.Length > 0)
                current.Claimed = JsonSerializer.Serialize(JsonSerializer.Deserialize<HashSet<int>>(current.Claimed)!.Concat(ids));
            var result = respond(account, new(ids, awards, items, Objectives(current)), now);
            if (key is not null && ids.Length > 0) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, cancellationToken);

    public Task<JsonObject?> ListAsync(AccountSession session, Func<ZombieRank[], long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteZombieAsync<JsonObject>(session, async (_, _, _, standings, now, cancellation) =>
        {
            var rows = Rank(await standings.ReadSeasonAsync(ZombieSeason.At(now).Key, cancellation)).Take(50).ToArray();
            if (rows.Length == 0) return respond(rows, now);
            var profiles = await standings.ReadProfilesAsync(rows.Select(row => row.Standing.AccountId).ToArray(), cancellation);
            return respond(rows.Select(row => row with { Profile = profiles.GetValueOrDefault(row.Standing.AccountId) }).ToArray(), now);
        }, token);

    public Task<JsonObject?> RankDetailAsync(AccountSession session, long target,
        Func<ZombieRankDetail?, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteZombieAsync<JsonObject>(session, async (_, _, _, standings, now, cancellation) =>
        {
            var season = ZombieSeason.At(now);
            var current = Rank(await standings.ReadSeasonAsync(season.Key, cancellation))
                .FirstOrDefault(rank => rank.Standing.AccountId == target)?.Standing;
            if (current is null) return respond(null, now);
            var history = await standings.ReadAccountAsync(target, current.Generation, cancellation);
            return respond(new(current, history.Max(row => row.TopStep), history.Max(row => row.Score)), now);
        }, token);

    public async Task<ZombieObjectiveProgress[]> ProgressAsync(AccountSession session, CancellationToken token)
    {
        var rows = await accounts.ExecuteZombieAsync<ZombieObjectiveProgress[]>(session, async (_, _, _, standings, now, cancellation) =>
            Objectives((await standings.ReadAccountAsync(cancellation)).SingleOrDefault(row => row.Season == ZombieSeason.At(now).Key)), token);
        return rows ?? [];
    }

    private static ZombieRank[] Rank(IEnumerable<ZombieStanding> standings) => standings.Where(row => row.Score > 0)
        .OrderByDescending(row => row.Score).ThenBy(row => row.ScoredAt).ThenBy(row => row.AccountId).ThenBy(row => row.Generation)
        .DistinctBy(row => row.AccountId)
        .Select((row, index) => new ZombieRank(index + 1, row)).ToArray();

    private ZombieObjectiveProgress[] Objectives(ZombieStanding? standing)
    {
        var claimed = standing is null ? [] : JsonSerializer.Deserialize<HashSet<int>>(standing.Claimed)!;
        int Count(ZombieObjective row) => row.Kind switch
        {
            256 when row.Parameter == 3 => standing?.ClearsAtLeastThree ?? 0,
            256 when row.Parameter == 2 => standing?.ClearsAtLeastTwo ?? 0,
            256 => standing?.Clears ?? 0,
            257 => standing?.Kills ?? 0,
            _ => 0,
        };
        var weeklyComplete = rules.Objectives.Count(row => row.Category == 1308 && Count(row) >= row.Target);
        return rules.Objectives.Select(row =>
        {
            var count = Math.Min(row.Target, row.Kind == 20 ? weeklyComplete : Count(row));
            return new ZombieObjectiveProgress(row.Id, count, claimed.Contains(row.Id) ? 2 : count >= row.Target ? 1 : 0);
        }).ToArray();
    }
}
