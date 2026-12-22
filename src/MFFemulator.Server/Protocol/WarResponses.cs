using System.Globalization;
using System.Text;
using static MFFemulator.Server.Protocol.WarFields;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Server.Protocol;

internal sealed class WarResponses(WarBattleService battles, WarMissionService missions, DynamicStoryService dynamicStory,
    EpicQuestService epic, StoryPiecesService storyPieces,
    HiddenStoryService hiddenStory)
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
        Reply(now, new() { ["dynamicStoryInfo"] = dynamicStory.Info(account), ["unreadMailCount"] = MailboxService.Count(account, now) });

    public JsonObject? HiddenStoryInfo(Account account, string? id, long now)
    {
        var overview = hiddenStory.Overview(account, now);
        if (id is null) return Reply(now, overview);
        if (hiddenStory.Room(account, id, now) is not { } room) return null;
        overview["storyHiddenInfo"] = room;
        return Reply(now, overview);
    }

    public bool IsSweep(IReadOnlyDictionary<string, string> fields) => fields.GetValueOrDefault("itemType") == "301" &&
        Number(fields, "stageID", out var stage) && battles.SupportsSweep(stage);

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken)
    {
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        if (operation == "OpenStoryHidden")
            return Number(fields, "grade", out var grade)
                ? hiddenStory.OpenAsync(session, grade, fingerprint, HiddenStoryOpened, cancellationToken)
                : Task.FromResult<JsonObject?>(null);
        if (operation == "GetStoryHiddenDailyReward")
            return hiddenStory.ClaimDailyAsync(session, fingerprint, (account, awards, overview, now) =>
            {
                var desc = ProjectRewards(account, awards);
                CopyFields(desc, overview);
                desc["isSendMail"] = 0;
                return Reply(now, desc);
            }, cancellationToken);
        if (operation is "StartStoryHidden" or "FinishStoryHidden")
        {
            if (!Number(fields, "stageID", out var stageId) || !fields.TryGetValue("hdHash", out var room))
                return Task.FromResult<JsonObject?>(null);
            if (operation == "StartStoryHidden")
            {
                if (!fields.TryGetValue("heroes", out var encoded) || HeroGroups(encoded) is not { } team)
                    return Task.FromResult<JsonObject?>(null);
                Number(fields, "autoRunCount", out var autoRun);
                long.TryParse(fields.GetValueOrDefault("autoRunClearTicketISN"), NumberStyles.None, CultureInfo.InvariantCulture,
                    out var serial);
                return hiddenStory.StartAsync(session, room, stageId, team, fingerprint, HiddenStoryStarted, cancellationToken,
                    autoRun, serial);
            }
            return fields.TryGetValue("gameKey", out var gameKey) && fields.TryGetValue("finished", out var cleared)
                ? hiddenStory.FinishAsync(session, room, stageId, gameKey, IsSet(cleared), HiddenStoryFinished, cancellationToken)
                : Task.FromResult<JsonObject?>(null);
        }
        if (operation == "CombineStoryReward")
        {
            if ((!Number(fields, "theme", out var theme) && !Number(fields, "themeID", out theme)) ||
                !Number(fields, "difficulty", out var difficulty)) return Task.FromResult<JsonObject?>(null);
            if (!Number(fields, "combineCount", out var combineCount)) combineCount = 1;
            var encoded = fields.GetValueOrDefault("isns");
            if (string.IsNullOrWhiteSpace(encoded)) return Task.FromResult<JsonObject?>(null);
            var serialText = encoded.All(character => char.IsAsciiDigit(character) || character == ',')
                ? encoded : Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            var serials = new List<long>();
            foreach (var value in serialText.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var serial))
                    return Task.FromResult<JsonObject?>(null);
                serials.Add(serial);
            }
            if (serials.Count == 0) return Task.FromResult<JsonObject?>(null);
            return storyPieces.CombineAsync(session, theme, difficulty, serials, combineCount, fingerprint,
                StoryCombineReply, cancellationToken);
        }
        if (operation == "ComposeStoryShard")
        {
            if (!Number(fields, "themeID", out var theme) || !Number(fields, "difficulty", out var difficulty) ||
                !Number(fields, "randomType", out var kind) || !Number(fields, "count", out var count) ||
                !long.TryParse(fields.GetValueOrDefault("isn"), NumberStyles.None, CultureInfo.InvariantCulture, out var serial))
                return Task.FromResult<JsonObject?>(null);
            Number(fields, "exchangeID", out var exchange);
            return storyPieces.ComposeAsync(session, theme, difficulty, serial, kind, count, exchange, fingerprint,
                StoryComposeReply, cancellationToken);
        }
        if (operation == "GetAdditionalHero")
            return Number(fields, "group", out var rewardGroup)
                ? epic.ClaimAdditionalHeroAsync(session, rewardGroup, (hero, now) => Reply(now, new() { ["getHero"] = hero }),
                    cancellationToken)
                : Task.FromResult<JsonObject?>(null);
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
        if (operation is "StartEpicQuest" or "ResearchEpicQuest" or "ClaimEpicQuestRewards")
        {
            if (!Number(fields, "eqgi", out var group)) return Task.FromResult<JsonObject?>(null);
            if (operation == "StartEpicQuest")
                return epic.StartAsync(session, group, fingerprint, EpicReply, cancellationToken);
            if (operation == "ClaimEpicQuestRewards")
                return epic.ClaimAsync(session, group, fingerprint, EpicReply, cancellationToken);
            var serials = new[] { fields.GetValueOrDefault("eqrpISN"), fields.GetValueOrDefault("eqrpISN2") }
                .Select(value => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
                .ToArray();
            return epic.ResearchAsync(session, group, serials, IsSet(fields.GetValueOrDefault("useCash")),
                fingerprint, (account, result, now) => EpicReply(account, result, now, serials), cancellationToken);
        }
        if (operation == "GetFarmingMissionReward")
            return missions.ClaimDimensionAsync(session, IsSet(fields.GetValueOrDefault("rewardAll")),
                fingerprint, DimensionReward, cancellationToken);
        if (operation == "GetEpicQuestCollectionReward")
            return Number(fields, "collectionID", out var collection)
                ? epic.ClaimCollectionAsync(session, collection, fingerprint, EpicCollectionReward, cancellationToken)
                : Task.FromResult<JsonObject?>(null);
        if (operation == "ChangeFarmingRewardHero")
            return missions.ChangeDimensionHeroesAsync(session, fingerprint, (account, now, changed) =>
            {
                var reply = FarmingInfo(account, now);
                if (changed) reply["desc"]!["eqInfo"] = epic.Info(account);
                return reply;
            }, cancellationToken);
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
            if (!long.TryParse(fields.GetValueOrDefault("hiddenTicketISN", "0"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var hidden)) return Task.FromResult<JsonObject?>(null);
            return battles.StartAsync(session, new(stage, energy, fingerprint, hidden), Start, cancellationToken);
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

    private JsonObject EpicReply(Account account, EpicQuestChange result, long now) => EpicReply(account, result, now, []);

    private JsonObject EpicReply(Account account, EpicQuestChange result, long now, IReadOnlyList<long> requestedMaterials)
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
        if (result.Agent is { } agent) desc["aro"] = agent;
        if (result.Used is { Count: > 0 } used)
        {
            for (var slot = 0; slot < requestedMaterials.Count; slot++)
            {
                var serial = requestedMaterials[slot];
                if (used.FirstOrDefault(item => item.InstanceId == serial) is not { } balance) continue;
                var suffix = slot == 0 ? "" : "2";
                desc["isn" + suffix] = balance.InstanceId;
                desc["qty" + suffix] = balance.Quantity;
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
        if (result.HiddenTicket is { } hidden)
        {
            // StartStageOk applies the inventory change through the generic ticket fields.
            desc["ticketIsn"] = hidden.InstanceId;
            desc["ticketQty"] = hidden.Quantity;
            desc["ticketRequired"] = 1;
            desc["hiddenTicketISN"] = hidden.InstanceId;
            desc["hiddenTicketQty"] = hidden.Quantity;
            desc["isUsingHiddenTicket"] = true;
            desc["updateItemList"] = new JsonArray(new JsonObject
                { ["isn"] = hidden.InstanceId, ["id"] = battles.HiddenTicketItem, ["type"] = 316, ["qty"] = hidden.Quantity });
        }
        if (result.EpicProgressChanged) desc["eqInfo"] = epic.Info(account);
        return Reply(now, desc);
    }

    private JsonObject Finish(Account account, WarBattleFinished result, long now)
    {
        var items = result.Items.Concat(result.LegendLoot?.Granted.Items ?? []).DistinctBy(item => item.InstanceId);
        var desc = ProjectRewards(account, new(result.Rewards, items.ToArray()));
        desc["stageID"] = result.Stage;
        if (battles.IsDimensionStage(result.Stage))
            desc["farmingMaxClearDifficulty"] = missions.DimensionMaxClearDifficulty(account);
        if (result.Contribution != 0)
        {
            desc["addFMScore"] = result.Contribution;
            desc["fInfo"] = missions.DimensionInfo(account, now);
        }
        if (result.Episode is { } episode) WriteEpisode(account, desc, episode, now);
        if (result.LegendLoot is { } loot) WriteLegendLoot(desc, loot);
        if (result.LegendLoot?.Emblems is { } newEmblems) desc["userEmblemInfo"] = newEmblems.State;
        DispatchHandler.ProjectBattle(desc, result, account, now);
        if (result.DimensionTarget is { } hero)
            desc["rewardhero"] = new JsonArray(BattleReward(hero));
        if (result.HiddenReward is { } hidden)
        {
            desc["isUsingHiddenTicket"] = true;
            desc["isHiddenOpenCount"] = 1;
            desc["bonusHiddenItems"] = new JsonArray(BattleReward(hidden with { Type = 100 }));
        }
        if (result.HiddenTicket is { } ticket)
        {
            desc["isUsingHiddenTicket"] = true;
            desc["hiddenTicketISN"] = ticket.InstanceId;
            desc["hiddenTicketQty"] = ticket.Quantity;
        }
        if (result.TodayPlays is { } today) desc["todayStagePlayCount"] = today;
        if (result.CollectionPart is { } part)
            WriteEpicParts(account, desc, [PartRow(part, 0)]);
        StageCollectionRequests.WriteDrop(desc, result.Archive);
        WriteShield(desc, result.Shield);
        WriteEpicSearch(desc, result.EpicSearchGroups ?? []);
        if (result.EpicProgressChanged) desc["eqInfo"] = epic.Info(account);
        if (result.FuturePassPoints > 0) desc["addFuturePassPoint"] = result.FuturePassPoints;
        return Reply(now, desc);
    }

    private JsonObject CompleteEpisode(Account account, EpisodeCompletion result, long now)
    {
        var desc = ProjectRewards(account, result.Granted);
        WriteEpisode(account, desc, result, now);
        return Reply(now, desc);
    }

    private void WriteEpisode(Account account, JsonObject desc, EpisodeCompletion result, long now)
    {
        desc["completeEpisodeID"] = result.Episode;
        desc["dynamicStoryInfo"] = dynamicStory.Info(account);
        // The episode callback enumerates an object of reward groups.
        // Each group carries its own inventory and emblem updates.
        var rewards = new JsonObject();
        if (result.Granted.Rewards.Count > 0 || result.Emblems is not null)
            rewards["1"] = EpisodeRewardGroup(result.Granted, result.Emblems);
        if (result.Extra is { } extra)
            rewards["2"] = EpisodeRewardGroup(extra, result.ExtraEmblems);
        if (rewards.Count > 0) desc["dynamicReward"] = rewards;
        if (result.Mailed)
        {
            desc["isSendMail"] = 1;
            desc["unreadMailCount"] = MailboxService.Count(account, now);
        }
    }

    private static JsonObject EpisodeRewardGroup(WarMissionRewards result, ShopEmblemGrants? emblems)
    {
        var group = new JsonObject
        {
            ["attachedItemList"] = RewardRows(result.Rewards),
            ["updateItemList"] = new JsonArray(result.Items.Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray()),
        };
        if (emblems is not null) group["attachEmblemList"] = EmblemAttachments(emblems);
        return group;
    }

    internal static JsonArray EmblemAttachments(ShopEmblemGrants emblems) =>
        new(emblems.Added.Select(id => (JsonNode)new JsonObject
            { ["level"] = 1, ["emblemID"] = id }).Concat(emblems.Converted.Select(row => (JsonNode)new JsonObject
            {
                ["emblemID"] = row.Id, ["replaceItemID"] = row.Material, ["replaceQty"] = row.Quantity,
            })).ToArray());

    private JsonObject DimensionReward(Account account, DimensionRewardClaim result, long now)
    {
        var desc = ProjectRewards(account, result.Rewards);
        desc["fInfo"] = missions.DimensionInfo(account, now);
        desc["isSendMail"] = result.Mailed ? 3 : 0;
        if (result.Mailed) desc["unreadMailCount"] = MailboxService.Count(account, now);
        if (result.EpicProgressChanged) desc["eqInfo"] = epic.Info(account);
        if (result.FuturePassPoints > 0) desc["addFuturePassPoint"] = result.FuturePassPoints;
        return Reply(now, desc);
    }

    private JsonObject SweepReply(Account account, WarSweep result, long now)
    {
        var items = result.Clears.SelectMany(clear => clear.Items.Concat(clear.LegendLoot?.Granted.Items ?? [])
                .Concat(clear.Episode?.Extra?.Items ?? []).Concat(clear.Episode?.Granted.Items ?? []))
            .DistinctBy(item => item.InstanceId).ToArray();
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
        desc["clearTicketRewardList"] = new JsonArray(result.Clears.Select((clear, step) =>
        {
            var row = new JsonObject
            {
                ["clearStep"] = step,
                ["addFMScore"] = clear.Contribution,
                ["getCoins"] = clear.Rewards.Where(reward => reward.Type == 3).Sum(reward => reward.Quantity),
                ["getItems"] = new JsonArray(clear.Rewards.Where(reward => reward.Type == 100).Select(BattleReward).ToArray()),
                ["rewardhero"] = clear.DimensionTarget is { } hero ? new JsonArray(BattleReward(hero)) : new JsonArray(),
                ["bonusHiddenItems"] = clear.HiddenReward is { } hidden ? new JsonArray(BattleReward(hidden with { Type = 100 })) :
                    new JsonArray(),
            };
            if (clear.LegendLoot is { } loot) WriteLegendLoot(row, loot);
            if (clear.Archive is { } archive)
            {
                StageCollectionRequests.WriteDrop(row, archive);
                row.Remove("rCList");
                row.Remove("rCPList");
            }
            if (clear.Episode is { } episode)
            {
                var rewards = new JsonObject();
                if (episode.Granted.Rewards.Count > 0 || episode.Emblems is not null)
                    rewards["1"] = EpisodeRewardGroup(episode.Granted, episode.Emblems);
                if (episode.Extra is { } extra)
                    rewards["2"] = EpisodeRewardGroup(extra, episode.ExtraEmblems);
                if (rewards.Count > 0) row["dynamicReward"] = rewards;
            }
            return (JsonNode)row;
        }).ToArray());
        var parts = result.Clears.Select((clear, step) => clear.CollectionPart is { } part ? PartRow(part, step) : null)
            .OfType<JsonObject>().ToArray();
        var archives = result.Clears.Select(clear => clear.Archive).OfType<StageCollectionDrop>().ToArray();
        StageCollectionRequests.WriteDrops(desc, archives);
        desc.Remove("collectionReward");
        WriteShield(desc, result.Shield);
        if (parts.Length > 0) WriteEpicParts(account, desc, parts);
        if (result.Dimension) desc["fInfo"] = missions.DimensionInfo(account, now);
        if (result.TodayPlays is { } today) desc["todayStagePlayCount"] = today;
        if (result.Legend)
        {
            desc["dynamicStoryInfo"] = dynamicStory.Info(account);
            desc["todayRemainHeroMapCount"] = result.Clears[^1].LegendLoot!.RemainingFragments;
            if (result.Clears.LastOrDefault(clear => clear.LegendLoot?.Emblems is not null)?.LegendLoot?.Emblems is { } newEmblems)
                desc["userEmblemInfo"] = newEmblems.State;
        }
        if (result.Clears.Any(clear => clear.Episode?.Mailed == true))
        {
            desc["isSendMail"] = 1;
            desc["unreadMailCount"] = MailboxService.Count(account, now);
        }
        WriteEpicSearch(desc, result.Clears.SelectMany(clear => clear.EpicSearchGroups ?? []));
        if (result.EpicProgressChanged) desc["eqInfo"] = epic.Info(account);
        if (result.FuturePassPoints > 0) desc["addFuturePassPoint"] = result.FuturePassPoints;
        return Reply(now, desc);
    }

    private static void WriteLegendLoot(JsonObject row, LegendBattleLoot loot)
    {
        row["getCoins"] = loot.Granted.Rewards.Where(reward => reward.Type == 3).Sum(reward => reward.Quantity);
        row["getItems"] = new JsonArray(loot.Granted.Rewards.Where(reward => reward.Type == 100)
            .Select(BattleReward).ToArray());
        row["todayRemainHeroMapCount"] = loot.RemainingFragments;
        if (loot.Emblems is not { } emblems) return;
        row["attachEmblemList"] = new JsonArray(emblems.Added.Select(id => (JsonNode)new JsonObject
        {
            ["emblemID"] = id, ["level"] = 1,
        }).Concat(emblems.Converted.Select(change => (JsonNode)new JsonObject
        {
            ["originalEmblem"] = change.Id, ["replaceItemID"] = change.Material, ["replaceQty"] = change.Quantity,
        })).ToArray());
    }

    private static JsonObject BattleReward(WarReward reward) => new()
        { ["itemID"] = reward.Value, ["itemType"] = reward.Type, ["itemQty"] = reward.Quantity, ["idx"] = 0 };

    private static void WriteEpicSearch(JsonObject desc, IEnumerable<int> groups)
    {
        var points = groups.GroupBy(group => group).Select(group => (JsonNode)new JsonObject
            { ["ei"] = group.Key, ["pt"] = group.Count() }).ToArray();
        if (points.Length > 0) desc["eqPoint"] = new JsonArray(points);
    }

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

    private static JsonObject StoryCombineReply(Account account, StoryCombine result, long now)
    {
        var desc = ProjectRewards(account, result.Award);
        desc["materialItems"] = new JsonArray(result.Materials.Select(row => (JsonNode)new JsonObject
            { ["isn"] = row.InstanceId, ["qty"] = row.Quantity }).ToArray());
        return Reply(now, desc);
    }

    private static JsonObject StoryComposeReply(Account account, StoryCombine result, long now)
    {
        var desc = ProjectRewards(account, result.Award);
        var updates = desc["updateItemList"]!.AsArray();
        foreach (var used in result.Materials)
        {
            var item = account.Items.SingleOrDefault(row => row.InstanceId == used.InstanceId);
            updates.Add(item is null ? new JsonObject { ["isn"] = used.InstanceId, ["qty"] = 0 } : InventoryChanges.ProjectItem(item));
        }
        desc["attachList"] = desc["attachedItemList"]!.DeepClone();
        return Reply(now, desc);
    }

    private static IReadOnlyList<int>? HeroGroups(string encoded)
    {
        var ids = new List<int>();
        foreach (var raw in Encoding.UTF8.GetString(Convert.FromBase64String(encoded)).Split(','))
        {
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var group)) return null;
            if (group > 0) ids.Add(group);
        }
        return ids;
    }

    private static void CopyFields(JsonObject target, JsonObject source)
    {
        foreach (var field in source) target[field.Key] = field.Value?.DeepClone();
    }

    private static JsonObject HiddenStoryOpened(Account account, HiddenStoryOpening result, long now)
    {
        var desc = result.Overview;
        desc["storyHiddenInfo"] = result.Room;
        desc["updateItemList"] = new JsonArray(result.Used.Select(row =>
        {
            var item = account.Items.SingleOrDefault(value => value.InstanceId == row.InstanceId);
            return (JsonNode)(item is null ? new JsonObject { ["isn"] = row.InstanceId, ["qty"] = 0 } :
                InventoryChanges.ProjectItem(item));
        }).ToArray());
        return Reply(now, desc);
    }

    private JsonObject HiddenStoryStarted(Account account, HiddenStoryStart result, long now)
    {
        var desc = new JsonObject
        {
            ["gameKey"] = result.GameKey, ["stageID"] = result.Stage.Id,
            ["expList"] = new JsonArray(Enumerable.Range(1, result.TeamSize).Select(slot => (JsonNode)new JsonObject
                { ["slot"] = slot, ["exp"] = 0, ["bestCond"] = 1 }).ToArray()),
            ["ugi"] = CurrencyChanges.Project(account), ["eqInfo"] = epic.Info(account),
        };
        return Reply(now, desc);
    }

    private static JsonObject HiddenStoryFinished(Account account, HiddenStoryFinish result, long now)
    {
        var items = result.Drops.Items.Concat(result.First.Items).DistinctBy(row => row.InstanceId).ToArray();
        var desc = ProjectRewards(account, new(result.Drops.Rewards, items));
        CopyFields(desc, result.Overview);
        desc["storyHiddenInfo"] = result.Room;
        desc["firstRewardList"] = RewardRows(result.First.Rewards);
        StageCollectionRequests.WriteDrop(desc, result.Collection);
        WriteShield(desc, result.Shield);
        if (result.FuturePassPoints > 0) desc["addFuturePassPoint"] = result.FuturePassPoints;
        if (result.ClearTicketsLeft is { } remaining) desc["clearTicketsLeft"] = remaining;
        desc["isSendMail"] = result.Mailed ? 1 : 0;
        if (result.Mailed) desc["unreadMailCount"] = MailboxService.Count(account, now);
        return Reply(now, desc);
    }

    private static void WriteShield(JsonObject desc, ShieldBattleExperience? earned)
    {
        if (earned is null) return;
        desc["sLv"] = earned.Level;
        desc["sExp"] = earned.Experience;
        desc["addShieldExp"] = earned.Added;
    }

}
