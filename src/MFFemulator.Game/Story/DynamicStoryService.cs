using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Story;

public sealed record EpisodeCompletion(int Episode, WarMissionRewards Granted, ShopEmblemGrants? Emblems = null);

public sealed class DynamicStoryService(IHeroGrowthAccountStore accounts, WarContent content,
    WarMissionService awards, EmblemService emblems, JsonObject initial)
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
                return respond(account, new(episode, new([], [])), now);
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

    internal EpisodeCompletion? CompleteBattle(Account account, int episode, int stage, long now) =>
        BattleEpisode(stage) is { } data && data.Id == episode &&
            (data.Type == 2 || ActiveBattle(account, stage) == episode)
            ? Complete(account, data, now, challengeVictory: data.Type == 2) : null;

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
        AccountProgressFragments.Save(account, Progress, info);
        var started = AccountProgressFragments.Read(account, Started);
        if ((int?)started?["id"] == episode.Id)
            AccountProgressFragments.Save(account, Started, new JsonObject { ["id"] = episode.Id, ["done"] = true });
        return new(episode.Id, new(fixedRewards, items), emblemUpdates);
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
