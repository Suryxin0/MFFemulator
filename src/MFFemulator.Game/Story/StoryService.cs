using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Story;

public sealed class StoryService(IStoryAccountStore accounts, StoryContent content,
    Func<int, int, int>? random = null, HeroGrowthContent? growth = null,
    MailboxService? mailbox = null, UniformService? uniforms = null, SquadService? squads = null,
    EpicQuestService? epic = null, StoryPiecesService? pieces = null, ShieldProgression? shield = null,
    FuturePassService? futurePass = null)
{
    private MailboxService Mailbox => mailbox ?? throw new InvalidDataException("Story reward requires MailboxService.");
    private readonly Func<int, int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private readonly Dictionary<int, StoryStage> stages = content.Stages.ToDictionary(stage => stage.StageId);

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken = default) =>
        accounts.ExecuteStoryAsync<JsonObject>(session, async (account, runs, now, token) =>
        {
            var fragment = account.Progress.SingleOrDefault(x => x.Name == "story");
            var state = fragment is null
                ? new JsonObject { ["themeInfo"] = content.Info["themeInfo"]!.DeepClone() }
                : JsonNode.Parse(fragment.ValueJson)!.AsObject();
            // Repair the omitted legacy M3 clear records transactionally, without
            // touching rewards or replay receipts. Login also projects this view.
            var stageInfo = StoryClearProgress.Project(account, state);
            StoryClearProgress.Save(account, stageInfo);
            ApplyUnlocks(state, stageInfo);
            JsonObject? response;
            if (operation == "GetStoryInfo") response = Envelope(account, state, now);
            else
            {
                if (!parameters.TryGetValue("stageID", out var stageText)
                    || !int.TryParse(stageText, out var stageId)) return null;
                if (!stages.TryGetValue(stageId, out var stage)) return null;
                if (operation == "StartStory" && stage.RequiredClearStages?.Any(required =>
                    !StoryClearProgress.HasCleared(stageInfo, required)) == true) return null;
                response = operation == "StartStory" ? await StartAsync(account, state, runs, stage, parameters, now, token)
                    : operation == "FinishStory" ? await FinishAsync(account, state, runs, stage, parameters, now, token) : null;
            }
            if (response is null) return null;
            if (fragment is null)
                account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "story", ValueJson = state.ToJsonString() });
            else fragment.ValueJson = state.ToJsonString();
            return response;
        }, cancellationToken);

    private async Task<JsonObject?> StartAsync(Account account, JsonObject state, IStoryRunStore runs, StoryStage stage,
        IReadOnlyDictionary<string, string> parameters, long now, CancellationToken cancellationToken)
    {
        if (!parameters.TryGetValue("heroes", out var encodedHeroes)) return null;
        var gids = Encoding.UTF8.GetString(Convert.FromBase64String(encodedHeroes)).Split(',').Select(long.Parse).ToArray();
        var heroes = gids.Select(gid => account.Characters.SingleOrDefault(x =>
            JsonNode.Parse(x.DetailsJson)!["gid"]!.GetValue<long>() == gid)).ToArray();
        if (heroes.Any(x => x is null)) return null;
        var key = parameters.GetValueOrDefault("cKey");
        var signature = key is null ? null : Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{stage.StageId}:{encodedHeroes}:{key}")));
        if (signature is not null && await runs.FindStartAsync(signature, cancellationToken) is { } previous)
            return JsonNode.Parse(previous.ValueJson)!["start"]!.DeepClone().AsObject();
        int gameKey;
        do { gameKey = RandomNumberGenerator.GetInt32(1, int.MaxValue); }
        while (await runs.FindAsync(gameKey.ToString(), cancellationToken) is not null);
        CurrencyChanges.Spend(account, "ge", stage.EnergyCost);
        var response = Envelope(account, state, now);
        var desc = response["desc"]!.AsObject();
        desc.Remove("themeInfo");
        desc.Remove("sbhsList");
        desc.Remove("sbhsEndTime");
        if (epic?.RecordEnergySpend(account, stage.EnergyCost) == true) desc["eqInfo"] = epic.Info(account);
        desc["stageID"] = stage.StageId;
        desc["gameKey"] = gameKey;
        desc["expList"] = new JsonArray(gids.Select((_, index) => (JsonNode)new JsonObject
        {
            ["slot"] = index + 1, ["exp"] = IsFirst(state, stage) ? stage.HeroExpFirst : stage.HeroExp,
            ["bestCond"] = 1
        }).ToArray());
        var run = new JsonObject
        {
            ["stageID"] = stage.StageId, ["heroes"] = JsonSerializer.SerializeToNode(gids), ["spentEnergyAmount"] = stage.EnergyCost,
            ["start"] = response.DeepClone(), ["finish"] = null
        };
        runs.Add(new StoryRun { GameKey = gameKey.ToString(), StageId = stage.StageId,
            ValueJson = run.ToJsonString() }, signature);
        return response;
    }

    private async Task<JsonObject?> FinishAsync(Account account, JsonObject state, IStoryRunStore runs, StoryStage stage,
        IReadOnlyDictionary<string, string> parameters, long now, CancellationToken cancellationToken)
    {
        if (!parameters.TryGetValue("gameKey", out var gameKey)
            || !parameters.TryGetValue("finished", out var finished)) return null;
        var storedRun = await runs.FindAsync(gameKey, cancellationToken);
        if (storedRun is null || storedRun.StageId != stage.StageId) return null;
        var run = JsonNode.Parse(storedRun.ValueJson)!.AsObject();
        if (run["finish"] is JsonObject receipt) return FuturePassService.ReplaySettlement(receipt);
        var cleared = finished is "1" or "true" or "True";
        var first = cleared && IsFirst(state, stage);
        var attachments = new JsonArray();
        var firstAttachments = new JsonArray();
        var newCostumes = new JsonArray();
        var beforeSquads = first && stage.FirstRewards.Any(x => x.Type == 700) ? squads?.Project(account, now) : null;
        var updated = new Dictionary<long, AccountItem>();
        var mailed = false;
        var epicProgress = false;
        var passPoints = 0;
        ShieldBattleExperience? shieldExperience = null;
        if (cleared)
        {
            var rewards = (first ? stage.FirstRewards : []).Select(reward => (Reward: reward, Dest: firstAttachments))
                .Concat(stage.ClearRewards.Select(reward => (Reward: reward, Dest: attachments)));
            foreach (var (reward, result) in rewards)
            {
                if (draw(0, 1_000_000) >= reward.Probability) continue;
                var quantity = draw(reward.MinQuantity, reward.MaxQuantity + 1);
                result.Add(new JsonObject { ["type"] = reward.Type, ["value"] = reward.Value,
                    ["qty"] = quantity, ["id"] = 0, ["hl"] = 0, ["orderID"] = 0 });
                switch (reward.Type)
                {
                    case 3:
                        CurrencyChanges.Add(account, "gcoin", quantity);
                        break;
                    case 300:
                        for (var count = 0; count < quantity; count++)
                            Mailbox.QueueRandom(account, 11, now, int.MaxValue, reward.Value);
                        mailed = true;
                        break;
                    case 307:
                        for (var count = 0; count < quantity; count++)
                            Mailbox.QueueItemSelector(account, 11, now, int.MaxValue, reward.Value);
                        mailed = true;
                        break;
                    case 700:
                        if (uniforms!.GrantReward(account, reward.Value, now) is { } costume) newCostumes.Add(costume);
                        break;
                    default:
                        foreach (var item in InventoryChanges.Add(account, reward.Value, reward.ItemType, reward.MaxStack, quantity))
                            updated[item.InstanceId] = item;
                        break;
                }
            }
            var info = StageMode(state, stage);
            if (first)
            {
                info["firstReward"]!.AsArray().Add(stage.StageId);
                info["firstRewardResetTime"] = now;
            }
            info["stageID"] = Math.Max(info["stageID"]!.GetValue<int>(), stage.NextStageId);
            var rank = parameters.TryGetValue("aliveCnt", out var aliveText) && int.TryParse(aliveText, out var alive)
                ? alive : run["heroes"]!.AsArray().Count;
            if (pieces?.DrawClear(account, stage, rank, run["heroes"]!.AsArray().Select(value => (long)value!).ToArray(),
                    draw) is { } extra)
            {
                attachments.Add(new JsonObject { ["type"] = extra.Type, ["value"] = extra.Value,
                    ["qty"] = extra.Quantity, ["id"] = 0, ["hl"] = 0, ["orderID"] = 0 });
                foreach (var item in pieces.Grant(account, extra)) updated[item.InstanceId] = item;
            }
            var stageInfo = StoryClearProgress.Project(account, state);
            StoryClearProgress.RecordClear(account, stageInfo, stage.StageId, rank);
            DailyAchievementEvents.Record(account, DailyAchievementActivity.StoryCleared);
            var stageType = stage.IsUltimate ? 50 : 49;
            passPoints = futurePass?.RecordStage(account, stageType, now) ?? 0;
            AchievementEvent.Record(account, AchievementActivity.ClearStage, stage.StageId);
            AchievementEvent.Record(account, AchievementActivity.ClearStageType, stageType);
            epicProgress = epic?.RecordClear(account, stage.StageId, stageType, stage.Chapter) == true;
            ApplyUnlocks(state, stageInfo);
            run["clearRank"] = rank;
            if (growth is not null && run["start"]?["desc"]?["expList"] is JsonArray experience)
            {
                var slots = run["heroes"]!.AsArray();
                for (var index = 0; index < slots.Count; index++)
                {
                    var gid = (long)slots[index]!;
                    var hero = account.Characters.Single(x => (long)JsonNode.Parse(x.DetailsJson)!["gid"]! == gid);
                    var exp = AllianceExperienceTerm.AddBattleBonus(account, (long)experience[index]!["exp"]!, now);
                    HeroExperience.Add(hero, exp, growth, draw);
                }
            }
            if ((long?)run["spentEnergyAmount"] is long spent)
                shieldExperience = shield?.AwardBattle(account, spent, now);
        }
        var response = Envelope(account, state, now);
        var desc = response["desc"]!.AsObject();
        if (content.FinishInfo is { } finishInfo)
            foreach (var field in finishInfo) desc[field.Key] = field.Value?.DeepClone();
        if (shieldExperience is { } gained)
        {
            desc["sLv"] = gained.Level;
            desc["sExp"] = gained.Experience;
            desc["addShieldExp"] = gained.Added;
        }
        if (passPoints > 0) desc["addFuturePassPoint"] = passPoints;
        desc.Remove("sbhsList");
        desc.Remove("sbhsEndTime");
        var gids = run["heroes"]!.AsArray().Select(x => x!.GetValue<long>()).ToArray();
        desc["Hero"] = new JsonArray(cleared ? gids.Select(gid => Hero(account.Characters.Single(x =>
            JsonNode.Parse(x.DetailsJson)!["gid"]!.GetValue<long>() == gid))).ToArray() : []);
        desc["attachedItemList"] = attachments;
        if (firstAttachments.Count > 0) desc["firstClearReward"] = firstAttachments;
        if (newCostumes.Count > 0) desc["newCostume"] = newCostumes;
        if (beforeSquads is not null && squads?.Changes(account, now, beforeSquads) is { } changedSquads)
            desc["updateSquadList"] = changedSquads;
        desc["updateItemList"] = new JsonArray(updated.Values.Select(Item).ToArray());
        desc["updatedAchievementList"] = new JsonArray();
        if (epicProgress) desc["eqInfo"] = epic!.Info(account);
        desc["isHeroExpFirst"] = first ? 1 : 0;
        desc["isSendMail"] = mailed ? 1 : 0;
        if (mailed) desc["unreadMailCount"] = MailboxService.Count(account, now);
        // EXP follows the persisted start offer. Legacy runs without expList
        // keep their old result semantics; no experience is invented on upgrade.
        run["cleared"] = cleared;
        run["finish"] = response.DeepClone();
        storedRun.ValueJson = run.ToJsonString();
        return response;
    }

    private JsonObject Envelope(Account account, JsonObject state, long now)
    {
        var desc = content.Info.DeepClone().AsObject();
        desc["ugi"] = CurrencyChanges.Project(account);
        desc["themeInfo"] = state["themeInfo"]!.DeepClone();
        return new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
    }

    private static JsonObject Theme(JsonObject state, StoryStage stage) =>
        state["themeInfo"]!.AsArray().Single(x => x!["themeID"]!.GetValue<int>() == stage.ThemeId)!.AsObject();

    private static JsonObject StageMode(JsonObject state, StoryStage stage) =>
        Theme(state, stage)[stage.IsUltimate ? "ultimateInfo" : "normalInfo"]!.AsObject();

    private static bool IsFirst(JsonObject state, StoryStage stage) =>
        !StageMode(state, stage)["firstReward"]!.AsArray()
            .Any(x => x!.GetValue<int>() == stage.StageId);

    private void ApplyUnlocks(JsonObject state, JsonObject stageInfo)
    {
        if (content.ThemeUnlockStages is null) return;
        foreach (var stage in content.Stages.Where(x => x.RequiredClearStages?.All(required =>
                     StoryClearProgress.HasCleared(stageInfo, required)) == true))
        {
            var mode = StageMode(state, stage);
            if ((int?)mode["stageID"] == 0) mode["stageID"] = stage.StageId;
        }
        foreach (var theme in state["themeInfo"]!.AsArray().OfType<JsonObject>())
        {
            var required = content.ThemeUnlockStages[(int)theme["themeID"]!];
            if (required == 0 || StoryClearProgress.HasCleared(stageInfo, required))
                theme["isLock"] = 0;
        }
    }

    private static JsonNode Hero(AccountCharacter hero)
    {
        var value = JsonNode.Parse(hero.DetailsJson)!.AsObject();
        value["id"] = hero.CharacterId;
        value["lv"] = hero.Level;
        value["exp"] = hero.Experience;
        return value;
    }

    private static JsonNode Item(AccountItem item)
    {
        var value = JsonNode.Parse(item.DetailsJson)!.AsObject();
        value["isn"] = item.InstanceId;
        value["id"] = item.ItemId;
        value["type"] = item.ItemType;
        value["qty"] = item.Quantity;
        return value;
    }
}
