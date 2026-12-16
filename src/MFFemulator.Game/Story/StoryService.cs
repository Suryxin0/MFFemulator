using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Story;

public sealed class StoryService(IStoryAccountStore accounts, StoryContent content,
    Func<int, int, int>? random = null)
{
    private readonly Func<int, int, int> draw = random ?? RandomNumberGenerator.GetInt32;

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
            StoryClearProgress.Save(account, StoryClearProgress.Project(account, state));
            JsonObject? response;
            if (operation == "GetStoryInfo") response = Envelope(account, state, now);
            else
            {
                if (!parameters.TryGetValue("stageID", out var stageText)
                    || !int.TryParse(stageText, out var stageId)) return null;
                var stage = content.Stages.SingleOrDefault(x => x.StageId == stageId);
                if (stage is null) return null; // Existing unimplemented-operation path owns the response.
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
        account.Balances.Single(x => x.Resource == "ge").Amount -= stage.EnergyCost;
        var metadata = account.Progress.Single(x => x.Name == "ugi");
        var ugi = JsonNode.Parse(metadata.ValueJson)!.AsObject();
        ugi["geCTime"] = now;
        metadata.ValueJson = ugi.ToJsonString();
        var response = Envelope(account, state, now);
        var desc = response["desc"]!.AsObject();
        desc.Remove("themeInfo");
        desc.Remove("sbhsList");
        desc.Remove("sbhsEndTime");
        desc["stageID"] = stage.StageId;
        desc["gameKey"] = gameKey;
        desc["expList"] = new JsonArray(gids.Select((_, index) => (JsonNode)new JsonObject
        {
            ["slot"] = index + 1, ["exp"] = IsFirst(state, stage) ? stage.HeroExpFirst : stage.HeroExp,
            ["bestCond"] = 1
        }).ToArray());
        var run = new JsonObject
        {
            ["stageID"] = stage.StageId, ["heroes"] = JsonSerializer.SerializeToNode(gids),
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
        if (run["finish"] is { } receipt) return receipt.DeepClone().AsObject();
        var cleared = finished is "1" or "true" or "True";
        var first = cleared && IsFirst(state, stage);
        var attachments = new JsonArray();
        var updated = new Dictionary<long, AccountItem>();
        if (cleared)
        {
            foreach (var reward in (first ? stage.FirstRewards : []).Concat(stage.ClearRewards))
            {
                if (draw(0, 1_000_000) >= reward.Probability) continue;
                var quantity = draw(reward.MinQuantity, reward.MaxQuantity + 1);
                attachments.Add(new JsonObject { ["type"] = reward.Type, ["value"] = reward.Value,
                    ["qty"] = quantity, ["id"] = 0, ["hl"] = 0, ["orderID"] = 0 });
                if (reward.Type == 3) account.Balances.Single(x => x.Resource == "gcoin").Amount += quantity;
                else AddItems(account, reward, quantity, updated);
            }
            var info = Theme(state, stage)["normalInfo"]!.AsObject();
            if (first)
            {
                info["firstReward"]!.AsArray().Add(stage.StageId);
                info["firstRewardResetTime"] = now;
            }
            info["stageID"] = Math.Max(info["stageID"]!.GetValue<int>(), stage.NextStageId);
            var rank = parameters.TryGetValue("aliveCnt", out var aliveText) && int.TryParse(aliveText, out var alive)
                ? alive : run["heroes"]!.AsArray().Count;
            StoryClearProgress.RecordClear(account, StoryClearProgress.Project(account, state), stage.StageId, rank);
            run["clearRank"] = rank;
        }
        var response = Envelope(account, state, now);
        var desc = response["desc"]!.AsObject();
        if (content.FinishInfo is { } finishInfo)
            foreach (var field in finishInfo) desc[field.Key] = field.Value?.DeepClone();
        desc.Remove("sbhsList");
        desc.Remove("sbhsEndTime");
        var gids = run["heroes"]!.AsArray().Select(x => x!.GetValue<long>()).ToArray();
        desc["Hero"] = new JsonArray(cleared ? gids.Select(gid => Hero(account.Characters.Single(x =>
            JsonNode.Parse(x.DetailsJson)!["gid"]!.GetValue<long>() == gid))).ToArray() : []);
        desc["attachedItemList"] = attachments;
        desc["updateItemList"] = new JsonArray(updated.Values.Select(Item).ToArray());
        desc["updatedAchievementList"] = new JsonArray();
        desc["isHeroExpFirst"] = first ? 1 : 0;
        desc["isSendMail"] = 0;
        // Starter heroes are level 60 in the captured finish vectors. Hero growth
        // below/above this baseline needs its own current level-table evidence.
        run["cleared"] = cleared;
        run["finish"] = response.DeepClone();
        storedRun.ValueJson = run.ToJsonString();
        return response;
    }

    private static void AddItems(Account account, StoryReward reward, int quantity,
        Dictionary<long, AccountItem> updated)
    {
        var remaining = quantity;
        var stacks = account.Items.Where(x => x.ItemId == reward.Value && x.ItemType == reward.ItemType
            && x.Quantity < reward.MaxStack).OrderBy(x => x.InstanceId).ToList();
        foreach (var item in stacks)
        {
            var amount = Math.Min(remaining, reward.MaxStack - item.Quantity);
            item.Quantity += amount;
            remaining -= (int)amount;
            updated[item.InstanceId] = item;
            if (remaining == 0) return;
        }
        while (remaining > 0)
        {
            var amount = Math.Min(remaining, reward.MaxStack);
            var item = new AccountItem { AccountId = account.Id,
                InstanceId = account.Items.Count == 0 ? 1 : account.Items.Max(x => x.InstanceId) + 1,
                ItemId = reward.Value, ItemType = reward.ItemType, Quantity = amount,
                DetailsJson = "{\"enPt\":0,\"opt\":\"\",\"lockYN\":0,\"wear\":0,\"enLv\":0}" };
            account.Items.Add(item);
            updated[item.InstanceId] = item;
            remaining -= amount;
        }
    }

    private JsonObject Envelope(Account account, JsonObject state, long now)
    {
        var desc = content.Info.DeepClone().AsObject();
        var ugi = JsonNode.Parse(account.Progress.Single(x => x.Name == "ugi").ValueJson)!.AsObject();
        foreach (var balance in account.Balances) ugi[balance.Resource] = balance.Amount;
        desc["ugi"] = ugi;
        desc["themeInfo"] = state["themeInfo"]!.DeepClone();
        return new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
    }

    private static JsonObject Theme(JsonObject state, StoryStage stage) =>
        state["themeInfo"]!.AsArray().Single(x => x!["themeID"]!.GetValue<int>() == stage.ThemeId)!.AsObject();

    private static bool IsFirst(JsonObject state, StoryStage stage) =>
        !Theme(state, stage)["normalInfo"]!["firstReward"]!.AsArray().Any(x => x!.GetValue<int>() == stage.StageId);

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
