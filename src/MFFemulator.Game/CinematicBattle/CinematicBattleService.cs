using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.CinematicBattle;

public sealed record CinematicFinish(string GameKey, bool Cleared, long BattleScore, int? ClearTime,
    long? RemainingHp, long? TotalHp, int? HitsTaken, IReadOnlyDictionary<int, int>? MobKills,
    IReadOnlyDictionary<int, int>? EnemySkills, IReadOnlyDictionary<int, int>? SkillHits,
    IReadOnlyDictionary<int, int>? MobHits);

public sealed record CinematicBattleResult(int StageId, long BattleScore, long GrowthScore, long BestScore, int Rank,
    IReadOnlyList<ShopReward> DailyRewards, IReadOnlyList<ShopReward> BonusRewards, JsonObject RewardView,
    StageCollectionDrop? Collection);

public sealed record CinematicPlayerScore(long AccountId, long Score, long RepresentativeHero, int RepresentativeIcon, string Nickname);

public sealed record CinematicRank(CinematicPlayerScore Player, int Rank);

public sealed record CinematicRanking(long Now, int Rank, long Score, IReadOnlyList<CinematicRank> Top);

public sealed class CinematicBattleService(IStoryAccountStore battles, IAccountReceiptStore transactions,
    CinematicBattleContent content, HeroGrowthContent growth, HigherGrowthContent heroes, UniformContent uniforms,
    MailboxService mailbox, ICinematicAccountStore rankings, StageCollectionService collections)
{
    private const string DayWindow = "cinematicBattleRewardDay";
    public const string ScoreField = "cinematicBattleScores";
    private const string Mode = "cinematicBattle";
    private const int StageType = 36;
    private readonly IReadOnlyDictionary<int, UniformRule> uniformRules = uniforms.Upgrades.Values.ToDictionary(row => row.Item);

    public JsonObject ProjectRewards(Account account, long now) => ProjectRewards(StoryClearProgress.Project(account), account, now);

    public bool HasStage(int stage) => content.Stages.ContainsKey(stage);

    public Task<CinematicRanking?> RankAsync(AccountSession session, int stage, CancellationToken cancellationToken) =>
        rankings.ExecuteCinematicAsync<CinematicRanking>(session, async (account, _, standings, now, token) =>
        {
            var key = Key(stage);
            var score = Score(AccountProgressFragments.Read(account, ScoreField), key);
            var ranked = (await standings.ReadOthersAsync(token)).Select(row => new
                {
                    row.AccountId, Score = Score(JsonNode.Parse(row.ScoresJson), key), row.ProfileJson, row.NicknameJson,
                })
                .Where(row => row.Score > 0)
                .Select(row => Player(row.AccountId, row.Score, row.ProfileJson is null ? null : JsonNode.Parse(row.ProfileJson),
                    PlayerProfile.Nickname(row.AccountId, row.NicknameJson)))
                .Append(Player(account.Id, score, AccountProgressFragments.Read(account, "accountInfo"), PlayerProfile.Nickname(account)))
                .Where(player => player.Score > 0)
                .OrderByDescending(player => player.Score).ThenBy(player => player.AccountId);
            var top = new List<CinematicRank>();
            var rank = 0;
            var previousScore = 0L;
            foreach (var player in ranked)
            {
                if (player.Score != previousScore) rank = top.Count + 1;
                top.Add(new(player, rank));
                previousScore = player.Score;
            }
            return new(now, top.Find(row => row.Player.AccountId == account.Id)?.Rank ?? 0, score, top);
        }, cancellationToken);

    public Task<JsonObject?> EnterAsync(AccountSession session, int stageId, string? fingerprint,
        Func<Account, JsonObject?, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, "enter", fingerprint, (account, now) =>
        {
            if (!content.Stages.TryGetValue(stageId, out var stage) || !CanEnter(account, stage, now)) return null;
            return respond(account, GrantHero(account, stage.HeroGift), now);
        }, token);

    public Task<JsonObject?> StartAsync(AccountSession session, int stageId, string? fingerprint,
        Func<Account, int, long, JsonObject> respond, CancellationToken token) =>
        battles.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, cancellationToken) =>
        {
            var key = fingerprint is null ? null : "cinematic:start:" + fingerprint;
            if (key is not null && await runs.FindStartAsync(key, cancellationToken) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!["start"]!.AsObject();
            if (!content.Stages.TryGetValue(stageId, out var stage) || !CanEnter(account, stage, now)) return null;
            int gameKey;
            do { gameKey = RandomNumberGenerator.GetInt32(1, int.MaxValue); }
            while (await runs.FindAsync(Key(gameKey), cancellationToken) is not null);
            var response = respond(account, gameKey, now);
            runs.Add(new StoryRun { GameKey = Key(gameKey), StageId = stageId,
                ValueJson = new JsonObject { ["mode"] = Mode, ["start"] = response.DeepClone(),
                    ["growthScore"] = GrowthScore(account, stage) }.ToJsonString() }, key);
            return response;
        }, token);

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string? fingerprint,
        Func<Account, long, JsonObject?> execute, CancellationToken token) =>
        transactions.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancellationToken) =>
        {
            var requestKey = fingerprint is null ? null : $"cinematic:{operation}:{fingerprint}";
            if (requestKey is not null && await receipts.FindAsync(requestKey, cancellationToken) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var response = execute(account, now);
            if (response is not null && requestKey is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = requestKey, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    public Task<JsonObject?> FinishAsync(AccountSession session, CinematicFinish request,
        Func<Account, CinematicBattleResult, long, JsonObject> respond, CancellationToken token) =>
        rankings.ExecuteCinematicAsync<JsonObject>(session, async (account, runs, standings, now, cancellationToken) =>
        {
            var run = await runs.FindAsync(request.GameKey, cancellationToken);
            if (run is null || !content.Stages.TryGetValue(run.StageId, out var stage)) return null;
            var saved = JsonNode.Parse(run.ValueJson)!.AsObject();
            if ((string?)saved["mode"] != Mode) return null;
            if (saved["finish"] is JsonObject previous) return previous;

            var stageInfo = StoryClearProgress.Project(account);
            var rewards = ProjectRewards(stageInfo, account, now);
            var daily = new List<ShopReward>();
            var bonus = new List<ShopReward>();
            var stageKey = Key(stage.StageId);
            var best = Score(AccountProgressFragments.Read(account, ScoreField), stageKey);
            var growthScore = 0L;
            StageCollectionDrop? collection = null;
            if (request.Cleared)
            {
                growthScore = (long?)saved["growthScore"] ?? GrowthScore(account, stage);
                var totalScore = checked(request.BattleScore + growthScore);
                AwardDaily(account, stage, rewards, now, daily);
                AwardBonuses(account, stage, request, totalScore, rewards, now, bonus);
                stageInfo["cinematicRewardList"] = rewards.DeepClone();
                StoryClearProgress.RecordClear(account, stageInfo, stage.StageId, rank: 0);
                AchievementEvent.Record(account, AchievementActivity.ClearCinematicBattle, stage.StageId);
                best = SaveBestScore(account, stageKey, best, totalScore);
                collection = collections.RollClear(account, stage.StageId, StageType, now);
            }
            var rank = best > 0
                ? 1 + (await standings.ReadOthersAsync(cancellationToken)).Count(row => Score(JsonNode.Parse(row.ScoresJson), stageKey) > best)
                : 0;
            var response = respond(account, new(stage.StageId, request.BattleScore, growthScore, best, rank, daily, bonus,
                rewards, collection), now);
            saved["finish"] = response.DeepClone();
            run.ValueJson = saved.ToJsonString();
            return response;
        }, token);

    private bool CanEnter(Account account, CinematicStage stage, long now)
    {
        var progress = StoryClearProgress.Project(account);
        return StoryClearProgress.HasCleared(progress, content.UnlockStage) &&
            (stage.Prerequisite == 0 || StoryClearProgress.HasCleared(progress, stage.Prerequisite)) &&
            (!stage.Extreme || !content.DeluxeOffers.TryGetValue(stage.ThemeId, out var offer) ||
                WarPaidEntitlement.OwnsAbility(account, offer.AbilityId, now));
    }

    private void AwardDaily(Account account, CinematicStage stage, JsonObject rewards, long now, List<ShopReward> result)
    {
        var count = (int?)rewards["cmrc"] ?? 0;
        var day = ShopService.ResetDay(now);
        // Older templates carry a count without its date. Preserve what was imported for this window.
        AccountProgressFragments.Save(account, DayWindow, JsonValue.Create(day)!);
        if (count >= content.RewardCount) return;

        var hero = FindHero(account, stage.HeroGroupId);
        var uniform = UniformGrade(account, stage.CostumeGroupId, now);
        var selected = content.DailyRewards[stage.HeroGrowReward].OrderByDescending(row => row.RewardGrade)
            .FirstOrDefault(row => (hero?.Grade ?? 0) >= row.HeroGrade && (hero?.Tier ?? 0) >= row.HeroTier &&
                uniform >= row.CostumeGrade);
        if (selected is not null && Queue(account, selected.Reward, now))
        {
            rewards["cmrc"] = checked(count + 1);
            result.Add(selected.Reward);
        }
    }

    private void AwardBonuses(Account account, CinematicStage stage, CinematicFinish attempt, long totalScore, JsonObject rewards,
        long now, List<ShopReward> result)
    {
        var rows = rewards["cmbrl"]!.AsArray();
        var progress = rows.OfType<JsonObject>().SingleOrDefault(row => (int?)row["cmstageID"] == stage.StageId);
        var received = progress?["cmbridl"]?.AsArray() ?? new JsonArray();
        var claimed = received.Select(row => (int)row!).ToHashSet();
        foreach (var rule in content.BonusRewards[stage.BonusGroup])
        {
            if (claimed.Contains(rule.RewardId) || !Satisfied(account, stage, rule, attempt, totalScore, now) ||
                !Queue(account, rule.Reward, now)) continue;
            received.Add(rule.RewardId);
            claimed.Add(rule.RewardId);
            result.Add(rule.Reward);
        }
        if (received.Count > 0 && progress is null)
            rows.Add(new JsonObject { ["cmstageID"] = stage.StageId, ["cmbridl"] = received });
    }

    private bool Satisfied(Account account, CinematicStage stage, CinematicBonus rule, CinematicFinish attempt, long totalScore, long now)
    {
        var owned = AccountHero(account, rule.ConditionValue);
        var hero = owned is null ? null : heroes.Heroes.GetValueOrDefault(owned.CharacterId);
        var details = owned is null ? null : JsonNode.Parse(owned.DetailsJson);
        return rule.ConditionType switch
        {
            1 => hero?.Grade >= rule.ConditionGrade,
            2 => UniformGrade(account, rule.ConditionValue, now) >= rule.ConditionGrade,
            3 => hero?.Tier >= rule.ConditionGrade,
            4 => content.Achievements.TryGetValue(rule.ConditionValue, out var goal) && Achieved(goal, stage, attempt, totalScore),
            5 => (int?)details?["attrLv"] >= rule.ConditionGrade,
            6 => details?["equipments"] is JsonArray items && items.OfType<JsonObject>()
                .SelectMany(item => item["uru"] as JsonArray ?? []).Count(slot => (bool?)slot?["amp"] == true) >= rule.ConditionGrade,
            7 => owned?.Level >= rule.ConditionGrade,
            8 => hero?.PotentialAwaken >= rule.ConditionGrade || details?["skill"] is JsonArray { Count: >= 7 },
            _ => false,
        };
    }

    private static bool Achieved(CinematicAchievement goal, CinematicStage stage, CinematicFinish attempt, long totalScore) => goal.AcheieveType switch
    {
        79 => goal.Value1 == stage.StageId && attempt.ClearTime is >= 0 && attempt.ClearTime <= goal.Value2,
        84 => goal.Value1 == stage.StageId && attempt.TotalHp is > 0 && attempt.RemainingHp is >= 0 &&
            (decimal)attempt.RemainingHp.Value * 100 >= (decimal)attempt.TotalHp.Value * goal.Value2,
        86 => goal.Value1 == stage.StageId && attempt.HitsTaken is >= 0 && attempt.HitsTaken <= goal.Value2,
        91 => goal.Value1 == stage.StageId && totalScore >= goal.Value2,
        124 => attempt.MobKills?.GetValueOrDefault(goal.Value1) <= goal.Value2,
        134 => attempt.EnemySkills?.GetValueOrDefault(goal.Value1) <= goal.Value2,
        135 => attempt.SkillHits?.GetValueOrDefault(goal.Value1) <= goal.Value2,
        151 => attempt.MobHits?.GetValueOrDefault(goal.Value1) <= goal.Value2,
        152 => attempt.MobKills?.GetValueOrDefault(goal.Value1) >= goal.Value2,
        153 => attempt.SkillHits?.GetValueOrDefault(goal.Value1) >= goal.Value2,
        _ => false,
    };

    private bool Queue(Account account, ShopReward reward, long now)
    {
        const int source = 1;
        const long expires = int.MaxValue;
        var mail = new MailReward(reward.Type, reward.Value, reward.Quantity, reward.Highlight, reward.Jackpot);
        if (!mailbox.SupportsShopReward(mail)) return false;
        switch (reward.Type)
        {
            case 300:
                if (!mailbox.SupportsRandomPool(reward.Value)) return false;
                mailbox.QueueRandom(account, source, now, expires, reward.Value);
                break;
            case 307:
                mailbox.QueueSelector(account, reward.Value, now);
                break;
            default:
                mailbox.QueueNormal(account, source, now, expires, mail);
                break;
        }
        return true;
    }

    private JsonObject? GrantHero(Account account, int gift)
    {
        if (gift == 0 || !heroes.Heroes.TryGetValue(gift, out var target) || AccountHero(account, target.Group) is not null ||
            !growth.Summons.TryGetValue(target.Group, out var initial)) return null;

        var snapshot = initial.Hero.DeepClone().AsObject();
        snapshot["id"] = target.Id;
        snapshot["grade"] = target.Grade;
        snapshot["mLv"] = target.MaximumLevel;
        if (snapshot.ContainsKey("tier")) snapshot["tier"] = target.Tier;
        snapshot["skill"] = new JsonArray(target.Skills.Select(skill => (JsonNode?)JsonValue.Create(skill)).ToArray());
        var hero = HeroGrowthService.Character(account.Id, snapshot);
        account.Characters.Add(hero);
        HeroAgentGrowth.Add(account, growth, growth.AgentGrowth[$"{target.Tier}:{target.Grade}"]);
        return HeroGrowthService.Snapshot(hero);
    }

    private HigherHero? FindHero(Account account, int group) => AccountHero(account, group) is { } owned
        ? heroes.Heroes.GetValueOrDefault(owned.CharacterId) : null;

    private long GrowthScore(Account account, CinematicStage stage)
    {
        if (AccountHero(account, stage.HeroGroupId) is not { } owned ||
            !heroes.Heroes.TryGetValue(owned.CharacterId, out var form)) return 0;
        var mastery = (int?)JsonNode.Parse(owned.DetailsJson)?["aLv"] ?? 0;
        // Each of the four components contributes up to 5% of the stage maximum.
        const int units = 240; // Common multiple of the four component maxima.
        var progress = Math.Clamp(form.Grade, 0, 6) * (units / 6) + Math.Clamp(form.Tier, 0, 4) * (units / 4) +
            Math.Clamp(mastery, 0, 6) * (units / 6) + Math.Clamp(owned.Level, 0, 80) * (units / 80);
        return (long)stage.MaximumBattleScore * progress / (20 * units);
    }

    private static AccountCharacter? AccountHero(Account account, int group) => account.Characters
        .SingleOrDefault(hero => (int?)JsonNode.Parse(hero.DetailsJson)?["gid"] == group);

    private int UniformGrade(Account account, int group, long now) => group == 0 ? 0 :
        (AccountProgressFragments.Read(account, "costumeInfo")?.AsArray().OfType<JsonObject>() ?? [])
            .Where(row => ((int?)row["cosGID"] ?? uniformRules.GetValueOrDefault((int?)row["cosID"] ?? 0)?.Group) == group &&
                UniformService.IsPermanentOwned(row, now))
            .Select(row => (int?)row["cosGrade"] ?? 0).DefaultIfEmpty().Max();

    private static JsonObject ProjectRewards(JsonObject stageInfo, Account account, long now)
    {
        var rewards = stageInfo["cinematicRewardList"]?.DeepClone().AsObject() ?? new JsonObject();
        if (rewards["cmbrl"] is null) rewards["cmbrl"] = new JsonArray();
        var day = (long?)AccountProgressFragments.Read(account, DayWindow);
        rewards["cmrc"] = day is null || day == ShopService.ResetDay(now) ? (int?)rewards["cmrc"] ?? 0 : 0;
        return rewards;
    }

    private static long SaveBestScore(Account account, string stage, long best, long battleScore)
    {
        if (battleScore <= best) return best;
        var scores = AccountProgressFragments.Read(account, ScoreField)?.AsObject() ?? new JsonObject();
        scores[stage] = battleScore;
        AccountProgressFragments.Save(account, ScoreField, scores);
        return battleScore;
    }

    private static long Score(JsonNode? scores, string stage) => (long?)scores?[stage] ?? 0;

    private static CinematicPlayerScore Player(long account, long score, JsonNode? profile, string nickname) =>
        new(account, score, (long?)profile?["repHeroId"] ?? 0, (int?)profile?["repIconId"] ?? 0, nickname);

    private static string Key(int value) => value.ToString(CultureInfo.InvariantCulture);
}
