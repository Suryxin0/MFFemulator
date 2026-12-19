using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Server.Protocol;

internal sealed class WarResponses(WarBattleService battles, WarMissionService missions, DynamicStoryService dynamicStory,
    DispatchService dispatch, EpicQuestService epic)
{
    public JsonObject FarmingInfo(Account account, long now)
    {
        var profile = JsonNode.Parse(account.Progress.Single(row => row.Name == "accountInfo").ValueJson)!;
        var wallet = CurrencyChanges.Project(account);
        return Reply(now, new()
        {
            ["chaoticStone"] = profile["chaoticStone"]?.DeepClone(),
            ["fInfo"] = missions.DimensionInfo(account, now),
            ["ugi"] = wallet,
            ["coin"] = wallet["gcoin"]?.DeepClone(),
        });
    }

    public JsonObject DynamicInfo(Account account, long now) =>
        Reply(now, new() { ["dynamicStoryInfo"] = dynamicStory.Info(account) });

    public bool IsSweep(IReadOnlyDictionary<string, string> fields) => fields.GetValueOrDefault("itemType") == "301" &&
        Number(fields, "stageID", out var stage) && battles.SupportsSweep(stage);

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken)
    {
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        if (operation is "GetEpicQuestAdditionalReward" or "GetEpicQuestAdditionalRewardAll")
        {
            if (!Number(fields, "eqgi", out var group)) return Task.FromResult<JsonObject?>(null);
            int? quest = null;
            if (operation == "GetEpicQuestAdditionalReward")
            {
                if (!Number(fields, "questID", out var questId)) return Task.FromResult<JsonObject?>(null);
                quest = questId;
            }
            return epic.ClaimDeluxeAsync(session, group, quest, fingerprint, DeluxeReward, cancellationToken);
        }
        if (operation == "DispatchHeroes")
        {
            if (!Number(fields, "chapter", out var chapter) || !fields.TryGetValue("dispatchList", out var list) ||
                Assignments(list) is not { } assignments) return Task.FromResult<JsonObject?>(null);
            return dispatch.AssignAsync(session, chapter, assignments, fingerprint,
                (row, now) => Reply(now, new() { ["dispatchChapter"] = row }), cancellationToken);
        }
        if (operation is "StartEpicQuest" or "ResearchEpicQuest" or "ClaimEpicQuestRewards")
        {
            if (!Number(fields, "eqgi", out var group)) return Task.FromResult<JsonObject?>(null);
            if (operation == "StartEpicQuest")
                return epic.StartAsync(session, group, fingerprint, EpicReply, cancellationToken);
            if (operation == "ClaimEpicQuestRewards")
                return epic.ClaimAsync(session, group, fingerprint, EpicReply, cancellationToken);
            var serials = new[] { fields.GetValueOrDefault("eqrpISN"), fields.GetValueOrDefault("eqrpISN2") }
                .Select(value => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
                .Where(id => id > 0).ToArray();
            return epic.ResearchAsync(session, group, serials, IsSet(fields.GetValueOrDefault("useCash")),
                fingerprint, EpicReply, cancellationToken);
        }
        if (operation == "GetFarmingMissionReward")
            return missions.ClaimDimensionAsync(session, IsSet(fields.GetValueOrDefault("rewardAll")),
                fingerprint, DimensionReward, cancellationToken);
        if (operation == "GetEpicQuestCollectionReward")
            return Number(fields, "collectionID", out var collection)
                ? epic.ClaimCollectionAsync(session, collection, fingerprint, EpicCollectionReward, cancellationToken)
                : Task.FromResult<JsonObject?>(null);
        if (operation == "ChangeFarmingRewardHero")
            return missions.ChangeDimensionHeroesAsync(session, fingerprint, FarmingInfo, cancellationToken);
        if (operation is "StartDynamicStoryEpisode" or "FinishDynamicStoryEpisode")
        {
            if (!Number(fields, "episodeID", out var episode)) return Task.FromResult<JsonObject?>(null);
            return operation == "StartDynamicStoryEpisode"
                ? dynamicStory.StartAsync(session, episode, fingerprint,
                    (account, id, now) => Reply(now, new() { ["startEpisodeID"] = id }), cancellationToken)
                : dynamicStory.FinishAsync(session, episode, fingerprint, CompleteEpisode, cancellationToken);
        }
        if (!Number(fields, "stageID", out var stage)) return Task.FromResult<JsonObject?>(null);
        if (operation == "UseItem")
        {
            if (!Number(fields, "ticketCount", out var count) ||
                !long.TryParse(fields.GetValueOrDefault("hiddenTicketISN", "0"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var hidden) ||
                !long.TryParse(fields.GetValueOrDefault("isn"), NumberStyles.None, CultureInfo.InvariantCulture, out var serial))
                return Task.FromResult<JsonObject?>(null);
            return battles.SweepAsync(session, stage, serial, count, hidden, fingerprint, SweepReply, cancellationToken);
        }
        if (operation == "StartStages")
        {
            var energy = !fields.TryGetValue("useEnergy", out var value) || IsSet(value);
            return battles.StartAsync(session, new(stage, energy, fingerprint), Start, cancellationToken);
        }
        if (operation != "FinishStages" || !fields.TryGetValue("gameKey", out var key) ||
            !fields.TryGetValue("finished", out var finished))
            return Task.FromResult<JsonObject?>(null);
        Number(fields, "rank", out var rank);
        Number(fields, "clearTime", out var elapsed);
        Number(fields, "survivedHeroCount", out var survived);
        Number(fields, "totalRemainHP", out var health);
        return battles.FinishAsync(session, new(stage, key, IsSet(finished), rank, elapsed, survived, health),
            Finish, cancellationToken);
    }

    private static IReadOnlyList<DispatchAssignment>? Assignments(string text)
    {
        var result = new List<DispatchAssignment>();
        foreach (var pair in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var values = pair.Split(':');
            if (values.Length != 2 || !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var slot) ||
                !int.TryParse(values[1], NumberStyles.None, CultureInfo.InvariantCulture, out var gid)) return null;
            result.Add(new(slot, gid));
        }
        return result;
    }

    private JsonObject EpicReply(Account account, EpicQuestChange result, long now)
    {
        var desc = ProjectRewards(account, result.Rewards);
        desc["eqInfo"] = epic.Info(account);
        desc["rewardType"] = result.ClaimedHeroReward?.Type ?? 0;
        desc["rewardChannel"] = 0;
        if (result.ClaimedHeroReward is { } reward)
        {
            desc["rewardChannel"] = 1;
            desc["rewardValue"] = reward.Value;
            desc["rewardQTY"] = reward.Quantity;
            desc["eqsrList"] = epic.DeluxeClaims(account);
        }
        desc["isSendMail"] = result.Mailed;
        if (result.Mailed) desc["unreadMailCount"] = MailboxService.Count(account, now);
        if (result.Hero is { } hero) desc["eqHero"] = hero;
        if (result.Representative is { } representative) desc["repHeroId"] = representative;
        if (result.Squad is { } squad) desc["updateSquadList"] = squad;
        if (result.Used is { Count: > 0 } used)
        {
            desc["isn"] = used[0].InstanceId;
            desc["qty"] = used[0].Quantity;
            if (used.Count > 1)
            {
                desc["isn2"] = used[1].InstanceId;
                desc["qty2"] = used[1].Quantity;
            }
        }
        return Reply(now, desc);
    }

    private static JsonObject EpicCollectionReward(Account account, int collection, EpicCollectionState state, long now) =>
        Reply(now, new()
        {
            ["collectionID"] = collection, ["eqcpList"] = state.Parts, ["eqcrList"] = state.Claimed,
            ["unreadMailCount"] = MailboxService.Count(account, now),
        });

    private JsonObject DeluxeReward(Account account, WarMissionRewards rewards, long now)
    {
        var desc = ProjectRewards(account, rewards);
        var result = new JsonObject
        {
            ["addRewardChannel"] = 1, ["attachedItemList"] = desc["attachedItemList"]!.DeepClone(),
            ["updateItemList"] = desc["updateItemList"]!.DeepClone(),
        };
        desc["addRewardRet"] = result;
        desc["eqsrList"] = epic.DeluxeClaims(account);
        desc["repIconList"] = EpicQuestService.SpecialIcons(account);
        return Reply(now, desc);
    }

    private JsonObject Start(Account account, WarBattleStarted result, long now)
    {
        var wallet = CurrencyChanges.Project(account);
        var desc = new JsonObject
        {
            ["stageID"] = result.Stage, ["gameKey"] = result.GameKey, ["ugi"] = wallet,
            ["coin"] = wallet["gcoin"]?.DeepClone(), ["expList"] = new JsonArray(),
        };
        if (result.EpicProgressChanged) desc["eqInfo"] = epic.Info(account);
        return Reply(now, desc);
    }

    private JsonObject Finish(Account account, WarBattleFinished result, long now)
    {
        var desc = ProjectRewards(account, new(result.Rewards, result.Items));
        desc["stageID"] = result.Stage;
        if (battles.IsDimensionStage(result.Stage))
            desc["farmingMaxClearDifficulty"] = missions.DimensionMaxClearDifficulty(account);
        if (result.Contribution != 0)
        {
            desc["addFMScore"] = result.Contribution;
            desc["fInfo"] = missions.DimensionInfo(account, now);
        }
        if (result.Episode is { } episode) WriteEpisode(account, desc, episode);
        if (result.DispatchObjectives is { Count: > 0 } objectives) desc["updatedAchievementList"] = objectives;
        if (result.DispatchExperience is { } experience)
        {
            desc["dispatchLevel"] = experience.Level;
            desc["dispatchExp"] = experience.Experience;
            desc["addDispatchExp"] = experience.Earned;
            desc["addDispatchExpBonusRate"] = experience.BonusRate;
            desc["dispatchLevelReward"] = new JsonObject();
        }
        if (result.DimensionTarget is { } hero)
            desc["rewardhero"] = new JsonArray(BattleReward(hero));
        if (result.CollectionPart is { } part)
            WriteEpicParts(account, desc, [PartRow(part, 0)]);
        if (result.EpicProgressChanged) desc["eqInfo"] = epic.Info(account);
        return Reply(now, desc);
    }

    private JsonObject CompleteEpisode(Account account, EpisodeCompletion result, long now)
    {
        var desc = ProjectRewards(account, result.Granted);
        WriteEpisode(account, desc, result);
        return Reply(now, desc);
    }

    private void WriteEpisode(Account account, JsonObject desc, EpisodeCompletion result)
    {
        desc["completeEpisodeID"] = result.Episode;
        desc["dynamicStoryInfo"] = dynamicStory.Info(account);
        // The episode callback enumerates an object of reward groups.
        // Each group carries its own inventory and emblem updates.
        if (result.Granted.Rewards.Count > 0 || result.Emblems is not null)
        {
            var group = new JsonObject
            {
                ["attachedItemList"] = RewardRows(result.Granted.Rewards),
                ["updateItemList"] = new JsonArray(result.Granted.Items
                    .Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray()),
            };
            if (result.Emblems is { } emblems)
            {
                group["attachEmblemList"] = new JsonArray(emblems.Added.Select(id => (JsonNode)new JsonObject
                    { ["level"] = 1, ["emblemID"] = id }).Concat(emblems.Converted.Select(row => (JsonNode)new JsonObject
                    {
                        ["emblemID"] = row.Id, ["replaceItemID"] = row.Material, ["replaceQty"] = row.Quantity,
                    })).ToArray());
            }
            desc["dynamicReward"] = new JsonObject { ["1"] = group };
        }
    }

    private JsonObject DimensionReward(Account account, DimensionRewardClaim result, long now)
    {
        var desc = ProjectRewards(account, result.Rewards);
        desc["fInfo"] = missions.DimensionInfo(account, now);
        desc["isSendMail"] = result.Mailed ? 3 : 0;
        if (result.Mailed) desc["unreadMailCount"] = MailboxService.Count(account, now);
        if (result.EpicProgressChanged) desc["eqInfo"] = epic.Info(account);
        return Reply(now, desc);
    }

    private JsonObject SweepReply(Account account, WarSweep result, long now)
    {
        var items = result.Clears.SelectMany(clear => clear.Items).DistinctBy(item => item.InstanceId).ToArray();
        var desc = ProjectRewards(account, new([], items));
        desc["isn"] = result.Ticket.InstanceId;
        desc["qty"] = result.Ticket.Quantity;
        desc["itemtype"] = 301;
        desc["cTicket"] = result.Ticket.Quantity;
        desc["clientSendTicketCount"] = result.Clears.Count;
        desc["useClearTicketCount"] = result.Clears.Count;
        desc["clearTicketUseCnt"] = result.TicketCost;
        desc["isUsingHiddenTicket"] = result.HiddenTicket is not null;
        desc["isHiddenOpenCount"] = result.HiddenTicket is null ? 0 : result.Clears.Count;
        if (result.HiddenTicket is { } hiddenTicket)
        {
            desc["hiddenTicketISN"] = hiddenTicket.InstanceId;
            desc["hiddenTicketQty"] = hiddenTicket.Quantity;
        }
        desc["clearTicketRewardList"] = new JsonArray(result.Clears.Select((clear, step) => (JsonNode)new JsonObject
        {
            ["clearStep"] = step,
            ["addFMScore"] = clear.Contribution,
            ["getCoins"] = clear.Rewards.Where(reward => reward.Type == 3).Sum(reward => reward.Quantity),
            ["getItems"] = new JsonArray(clear.Rewards.Where(reward => reward.Type == 100).Select(BattleReward).ToArray()),
            ["rewardhero"] = clear.DimensionTarget is { } hero ? new JsonArray(BattleReward(hero)) : new JsonArray(),
            ["bonusHiddenItems"] = clear.HiddenReward is { } hidden ? new JsonArray(BattleReward(hidden with { Type = 100 })) :
                new JsonArray(),
        }).ToArray());
        var parts = result.Clears.Select((clear, step) => clear.CollectionPart is { } part ? PartRow(part, step) : null)
            .OfType<JsonObject>().ToArray();
        if (parts.Length > 0) WriteEpicParts(account, desc, parts);
        if (result.Dimension) desc["fInfo"] = missions.DimensionInfo(account, now);
        if (result.EpicProgressChanged) desc["eqInfo"] = epic.Info(account);
        return Reply(now, desc);
    }

    private static JsonObject BattleReward(WarReward reward) => new()
        { ["itemID"] = reward.Value, ["itemType"] = reward.Type, ["itemQty"] = reward.Quantity, ["idx"] = 0 };

    private static JsonObject PartRow(EpicPartDrop part, int step) =>
        new() { ["clearStep"] = step, ["partsID"] = part.Part, ["qty"] = part.Quantity };

    private static void WriteEpicParts(Account account, JsonObject desc, JsonObject[] parts)
    {
        desc["collectedPartsList"] = new JsonArray(parts);
        var state = EpicQuestService.Collection(account);
        desc["eqcpList"] = state.Parts;
        desc["eqcrList"] = state.Claimed;
    }

    private static JsonObject ProjectRewards(Account account, WarMissionRewards result)
    {
        var wallet = CurrencyChanges.Project(account);
        var profile = JsonNode.Parse(account.Progress.Single(row => row.Name == "accountInfo").ValueJson)!;
        return new()
        {
            ["ugi"] = wallet, ["coin"] = wallet["gcoin"]?.DeepClone(),
            ["chaoticStone"] = profile["chaoticStone"]?.DeepClone(),
            ["attachedItemList"] = RewardRows(result.Rewards),
            ["updateItemList"] = new JsonArray(result.Items.Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray()),
        };
    }

    private static JsonArray RewardRows(IEnumerable<WarReward> rewards) =>
        new(rewards.Select(reward => (JsonNode)new JsonObject
        {
            ["type"] = reward.Type, ["value"] = reward.Value, ["qty"] = reward.Quantity,
            ["id"] = 0, ["hl"] = 0, ["orderID"] = 0,
        }).ToArray());

    private static bool Number(IReadOnlyDictionary<string, string> fields, string name, out int value) =>
        int.TryParse(fields.GetValueOrDefault(name), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static bool IsSet(string? value) => value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    private static JsonObject Reply(long now, JsonObject desc) => new() { ["err"] = 0, ["now"] = now, ["desc"] = desc };
}
