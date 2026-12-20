using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record EpisodeCompletion(int Episode, WarMissionRewards Granted, ShopEmblemGrants? Emblems = null,
    WarMissionRewards? Extra = null, ShopEmblemGrants? ExtraEmblems = null, bool Mailed = false);
public sealed record LegendBattleLoot(WarMissionRewards Granted, ShopEmblemGrants? Emblems, int RemainingFragments);
public sealed record LegendExtraClaim(WarMissionRewards Granted, ShopEmblemGrants? Emblems,
    IReadOnlyList<MailReward> Posted);

public sealed class DynamicStoryService(IHeroGrowthAccountStore accounts, WarContent content,
    WarMissionService awards, EmblemService emblems, JsonObject initial, ItemPackageContent packages, MailboxService mailbox)
{
    private const string Progress = "dynamicStoryInfo";
    private const string Started = "dynamicStartedEpisode";
    private readonly IReadOnlyDictionary<int, DynamicEpisode> battleEpisodes = content.Episodes.Values
        .Where(episode => episode.Stage > 0).ToDictionary(episode => episode.Stage);

    public void ValidateRewards()
    {
        foreach (var reward in content.EpisodeRewards.SelectMany(group => group))
            if (!awards.CanGrant(reward) && !(reward.Type == 100 && emblems.IsEmblem(reward.Value)))
                throw new InvalidDataException("The dynamic story contains an unsupported first-clear reward.");
    }

    public JsonObject Info(Account account) =>
        AccountProgressFragments.Read(account, Progress)?.AsObject() ?? initial.DeepClone().AsObject();

    public LegendExtraClaim? ClaimPurchasedExtras(Account account, int story, long now) =>
        ClaimClearedExtras(account, Info(account), story, now, mailAll: false);

    public bool HasLegacyExtras(Account account, long now)
    {
        var info = AccountProgressFragments.Read(account, Progress);
        return info is not null && content.EpisodeExtraAbilities.Any(entry =>
            WarPaidEntitlement.OwnsAbility(account, entry.Value, now) && EligibleEpisodes(info.AsObject(), entry.Key).Any());
    }

    public Task<JsonObject?> RecoverLegacyExtrasAsync(AccountSession session, Func<Account, long, JsonObject> respond,
        CancellationToken cancellationToken) => ExecuteAsync(session, "recover-extras", null, (account, now) =>
        {
            var info = Info(account);
            foreach (var story in content.EpisodeExtraAbilities.Keys)
                ClaimClearedExtras(account, info, story, now, mailAll: true);
            return respond(account, now);
        }, cancellationToken);

    private LegendExtraClaim? ClaimClearedExtras(Account account, JsonObject info, int story, long now, bool mailAll)
    {
        if (!content.EpisodeExtraAbilities.TryGetValue(story, out var ability) ||
            !WarPaidEntitlement.OwnsAbility(account, ability, now)) return null;
        var claim = ClaimExtras(account, EligibleEpisodes(info, story), now, mailAll);
        if (claim is not null) AccountProgressFragments.Save(account, Progress, info);
        return claim;
    }

    private IEnumerable<(DynamicEpisode Episode, JsonObject Row)> EligibleEpisodes(JsonObject info, int story) =>
        info["dynamicStory"]!.AsArray().OfType<JsonObject>()
            .Where(row => (int?)row["storyID"] == story).SelectMany(row => row["episode"]!.AsArray().OfType<JsonObject>())
            .Where(row => (int?)row["clearCount"] > 0 && (int?)row["plusReward"] is not > 0)
            .Select(row => (Episode: content.Episodes.GetValueOrDefault((int?)row["episodeID"] ?? 0), Row: row))
            .Where(entry => entry.Episode?.Story == story)
            .Select(entry => (entry.Episode!, entry.Row));

    public Task<JsonObject?> StartAsync(AccountSession session, int episode, string? fingerprint,
        Func<Account, int, long, JsonObject> respond, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "start", fingerprint, (account, now) =>
        {
            if (!content.Episodes.TryGetValue(episode, out var data)) return null;
            if (!Unlocked(account, data)) return null;
            AccountProgressFragments.Save(account, Started, new JsonObject { ["id"] = episode, ["done"] = false });
            return respond(account, episode, now);
        }, cancellationToken);

    public Task<JsonObject?> FinishAsync(AccountSession session, int episode, string? fingerprint,
        Func<Account, EpisodeCompletion, long, JsonObject> respond, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "finish", fingerprint, (account, now) =>
        {
            var started = AccountProgressFragments.Read(account, Started);
            if ((int?)started?["id"] != episode || !content.Episodes.TryGetValue(episode, out var data)) return null;
            if ((bool?)started!["done"] == true)
            {
                var info = Info(account);
                var row = Episodes(info, data.Story).OfType<JsonObject>()
                    .SingleOrDefault(value => (int?)value["episodeID"] == episode);
                var extra = row is null ? null : ClaimExtra(account, data, row, now);
                if (extra is not null) AccountProgressFragments.Save(account, Progress, info);
                return respond(account, new(episode, new([], []), Extra: extra?.Granted,
                    ExtraEmblems: extra?.Emblems, Mailed: extra?.Posted.Count > 0), now);
            }
            // The original episode screen sends this for both dialogue and
            // battles when it resumes. This path has no generic stage run.
            return respond(account, Complete(account, data, now), now);
        }, cancellationToken);

    internal int? ActiveBattle(Account account, int stage)
    {
        var active = AccountProgressFragments.Read(account, Started);
        return (bool?)active?["done"] != true && (int?)active?["id"] is { } id &&
            content.Episodes.TryGetValue(id, out var data) && data.Stage == stage ? id : null;
    }

    internal DynamicEpisode? BattleEpisode(int stage) => battleEpisodes.GetValueOrDefault(stage);

    internal bool Unlocked(Account account, DynamicEpisode episode)
    {
        var rows = Episodes(Info(account), episode.Story);
        return Cleared(rows, episode.Prerequisite) && Cleared(rows, episode.SecondPrerequisite);
    }

    internal EpisodeCompletion? CompleteBattle(Account account, int episode, int stage, long now, bool useRewards = true) =>
        BattleEpisode(stage) is { } data && data.Id == episode &&
            (data.Type == 2 || ActiveBattle(account, stage) == episode)
            ? Complete(account, data, now, challengeVictory: data.Type == 2 && useRewards) : null;

    internal bool SupportsChallengeSweep(WarStage stage) => stage.Type is 66 or 68 &&
        BattleEpisode(stage.Id) is { Type: 2 };

    internal LegendBattleLoot? AwardChallengeLoot(Account account, WarStage stage, long now, Func<int, int> draw)
    {
        if (!SupportsChallengeSweep(stage)) return null;
        var drops = content.StageDrops[stage.Id].ToArray();
        var rewards = new List<WarReward>
        {
            new(3, 0, stage.Type == 66 ? 2972 : 3051),
        };
        var materials = drops.Where(row => row is { Kind: 3, Item: 9821 }).ToArray();
        if (materials.Length > 0) rewards.Add(new(100, 9821, 4 + draw(3)));
        var window = AccountProgressFragments.Read(account, "legendFragmentWindow")?.AsObject() ?? new JsonObject();
        var end = ShopService.ResetDay(now);
        if ((long?)window["end"] != end)
        {
            window["end"] = end;
            window["counts"] = new JsonObject();
        }
        var counts = window["counts"]!.AsObject();
        var key = stage.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var count = (int?)counts[key] ?? 0;
        if (count < stage.DailyFragmentLimit)
        {
            foreach (var row in drops.Where(row => row.Kind == 4).DistinctBy(row => row.Item))
            {
                var (minimum, span) = stage.Id switch { 660105 => (4, 2), 680105 => (5, 3), _ => (4, 3) };
                var reward = new WarReward(100, row.Item, minimum + draw(span));
                if (awards.CanGrant(reward)) rewards.Add(reward);
            }
            counts[key] = ++count;
            AccountProgressFragments.Save(account, "legendFragmentWindow", window);
        }
        var emblemPool = drops.Where(row => row.Kind == 3 && emblems.IsEmblem(row.Item))
            .Select(row => row.Item).Distinct().ToArray();
        var gainedEmblems = emblemPool.Length > 0 && draw(100) < content.LegendEmblemDropPercent ? emblems.GrantShopRewards(account,
            Enumerable.Range(0, 2).Select(_ => new ShopReward(100, emblemPool[draw(emblemPool.Length)], 1)).ToArray(), now) : null;
        var items = rewards.SelectMany(reward => awards.Grant(account, reward)).Concat(gainedEmblems?.Items ?? [])
            .DistinctBy(item => item.InstanceId).ToArray();
        return new(new(rewards, items), gainedEmblems, Math.Max(0, stage.DailyFragmentLimit - count));
    }

    private EpisodeCompletion Complete(Account account, DynamicEpisode episode, long now, bool challengeVictory = false)
    {
        var info = Info(account);
        var rows = Episodes(info, episode.Story);
        var row = rows.OfType<JsonObject>().SingleOrDefault(x => (int?)x["episodeID"] == episode.Id);
        var first = row is null || ((int?)row["clearCount"] ?? 0) == 0;
        if (row is null)
        {
            row = new JsonObject { ["episodeID"] = episode.Id, ["plusReward"] = 0 };
            rows.Add(row);
        }
        row["clearCount"] = checked(((int?)row["clearCount"] ?? 0) + 1);
        if (challengeVictory && (int?)info["maxCashBox"] is > 0 and var maximum)
            info["cashBox"] = Math.Min(maximum, checked(((int?)info["cashBox"] ?? 0) + 20));
        var rewards = first ? content.EpisodeRewards[episode.RewardGroup].ToArray() : [];
        var fixedRewards = rewards.Where(awards.CanGrant).ToArray();
        var emblemRewards = rewards.Where(x => x.Type == 100 && emblems.IsEmblem(x.Value))
            .Select(x => new ShopReward(x.Type, x.Value, x.Quantity)).ToArray();
        var emblemUpdates = emblemRewards.Length > 0 ? emblems.GrantShopRewards(account, emblemRewards, now) : null;
        var items = fixedRewards.SelectMany(x => awards.Grant(account, x))
            .Concat(emblemUpdates?.Items ?? []).DistinctBy(item => item.InstanceId).ToArray();
        var extra = ClaimExtra(account, episode, row, now);
        AccountProgressFragments.Save(account, Progress, info);
        var started = AccountProgressFragments.Read(account, Started);
        if ((int?)started?["id"] == episode.Id)
            AccountProgressFragments.Save(account, Started, new JsonObject { ["id"] = episode.Id, ["done"] = true });
        return new(episode.Id, new(fixedRewards, items), emblemUpdates, extra?.Granted, extra?.Emblems, extra?.Posted.Count > 0);
    }

    private LegendExtraClaim? ClaimExtra(Account account, DynamicEpisode episode, JsonObject row, long now)
    {
        if ((int?)row["clearCount"] is not > 0 || (int?)row["plusReward"] is > 0 ||
            !content.EpisodeExtraAbilities.TryGetValue(episode.Story, out var ability) ||
            !WarPaidEntitlement.OwnsAbility(account, ability, now)) return null;
        return ClaimExtras(account, [(episode, row)], now, mailAll: false);
    }

    private LegendExtraClaim? ClaimExtras(Account account, IEnumerable<(DynamicEpisode Episode, JsonObject Row)> episodes,
        long now, bool mailAll)
    {
        var rewards = new List<WarReward>();
        var badges = new List<ShopReward>();
        var posted = new List<MailReward>();
        var awarded = false;
        foreach (var (episode, row) in episodes)
        {
            var candidates = content.EpisodeExtraRewards[episode.RewardGroup].ToArray();
            if (candidates.Length == 0 || !candidates.All(CanClaim)) continue;
            foreach (var candidate in candidates)
            {
                if (candidate.Type == 307)
                {
                    for (var copy = 0; copy < candidate.Quantity; copy++)
                    {
                        mailbox.QueueSelector(account, candidate.Value, now);
                        posted.Add(new(307, candidate.Value, 1));
                    }
                }
                else if (candidate.Type == 300)
                {
                    var choices = packages.Draws[candidate.Value];
                    var totalWeight = choices.Sum(choice => choice.Weight);
                    for (var copy = 0; copy < candidate.Quantity; copy++)
                    {
                        var roll = System.Security.Cryptography.RandomNumberGenerator.GetInt32(totalWeight);
                        var reward = choices.First(choice => (roll -= choice.Weight) < 0);
                        Add(reward.Type, reward.Value, reward.Quantity);
                    }
                }
                else Add(candidate.Type, candidate.Value, candidate.Quantity);
            }
            row["plusReward"] = 1;
            awarded = true;
        }
        if (!awarded) return null;
        if (mailAll)
        {
            foreach (var group in rewards.GroupBy(reward => (reward.Type, reward.Value)))
                mailbox.QueueGift(account, now, new(group.Key.Type, group.Key.Value, group.Sum(reward => reward.Quantity)));
            return new(new([], []), null, posted);
        }

        var grantedBadges = badges.Count > 0 ? emblems.GrantShopRewards(account, badges, now) : null;
        var items = rewards.SelectMany(reward => awards.Grant(account, reward)).Concat(grantedBadges?.Items ?? [])
            .DistinctBy(item => item.InstanceId).ToArray();
        return new(new(rewards, items), grantedBadges, posted);

        void Add(int type, int value, int count)
        {
            if (!mailAll && type == 100 && emblems.IsEmblem(value)) badges.Add(new(type, value, count));
            else rewards.Add(new(type, value, count));
        }

        bool CanClaim(WarReward reward) => reward.Type switch
        {
            307 => mailbox.SupportsSelector(reward.Value),
            300 => packages.Draws.TryGetValue(reward.Value, out var choices) &&
                choices.All(choice => CanGrant(new(choice.Type, choice.Value, choice.Quantity))),
            _ => CanGrant(reward),
        };

        bool CanGrant(WarReward reward) => awards.CanGrant(reward) || reward.Type == 100 && emblems.IsEmblem(reward.Value);
    }

    private static bool Cleared(JsonArray rows, int id) =>
        id == 0 || rows.OfType<JsonObject>().Any(x => (int?)x["episodeID"] == id && (int?)x["clearCount"] > 0);

    private static JsonArray Episodes(JsonObject info, int story)
    {
        var stories = info["dynamicStory"]!.AsArray();
        var row = stories.OfType<JsonObject>().SingleOrDefault(x => (int?)x["storyID"] == story);
        if (row is null)
        {
            row = new JsonObject { ["storyID"] = story, ["episode"] = new JsonArray() };
            stories.Add(row);
        }
        return row["episode"]!.AsArray();
    }

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string? fingerprint,
        Func<Account, long, JsonObject?> run, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : $"dynamic:{operation}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            if (run(account, now) is not { } result) return null;
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, cancellationToken);
}
