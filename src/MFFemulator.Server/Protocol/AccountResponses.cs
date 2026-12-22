using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Game.WorldEvent;
using MFFemulator.Game.Warzone;
using MFFemulator.Server.Protocol.Warzone;

namespace MFFemulator.Server.Protocol;

public sealed class AccountResponses(StartupResponses responses, ComicCardService? cards = null, SwordService? swords = null,
    EmblemService? emblems = null, SquadService? squads = null, ShopResponses? shop = null, WarMissionService? missions = null,
    DynamicStoryService? dynamicStory = null, DispatchService? dispatch = null, EpicQuestService? epic = null,
    HiddenStoryService? hiddenStory = null, WarBattleService? battles = null, PowerSavingThemeService? themes = null,
    WarzoneService? warzone = null, LobbyThemeService? lobbyThemes = null,
    WorldEventSchedule? worldEvent = null)
{
    public JsonObject Project(string operation, Account account, long now,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        var response = responses.Copy(operation == "RenewData" ? "SyncData" : operation, now);
        var desc = response["desc"]!.AsObject();
        var progress = account.Progress.ToDictionary(x => x.Name, x => x.ValueJson, StringComparer.Ordinal);
        if (epic is not null && (operation is "Login" or "Login2" or "GetAchievementList" || desc.ContainsKey("eqInfo")))
            desc["eqInfo"] = epic.Info(account);
        var ugi = CurrencyChanges.Project(account);
        if (operation is not ("SyncData" or "RenewData")) desc["ugi"] = ugi;
        if (desc.ContainsKey("aro") && progress.TryGetValue("aro", out var agent)) desc["aro"] = JsonNode.Parse(agent);

        if (operation is "SyncData" or "RenewData")
        {
            desc["inventory"] = ProjectInventory(account);
            if (operation == "SyncData" && warzone is not null) WarzoneRequests.WriteLobby(desc, warzone.Lobby(account, now));
            // RenewData.LoadJson uses defaults when these fields are absent.
            // Keep the 12.4.1 values present in both Login and official RenewData.
            if (operation == "RenewData")
            {
                var startup = responses.Copy("Login", now)["desc"]!;
                foreach (var field in new[] { "levelupPopupTabOpenYn", "specialGearAwakenOpenYn", "specialGearAwakenReset" })
                    desc[field] = startup[field]!.DeepClone();
            }
            return response;
        }

        if (operation == "ViewEnhancedHeroRank")
        {
            // Real samples echo the requested group. The old fixed hgi=1
            // associates every response with Iron Man in the client cache.
            // Score/rank remain the documented compatibility baseline until
            // their computation is independently migrated.
            if (parameters is not null && parameters.TryGetValue("hgi", out var groupText)
                && int.TryParse(groupText, out var group)) desc["hgi"] = group;
            return response;
        }
        if (operation == "AttendanceInfo")
        {
            // The client rebuilds the same term list from AttendanceInfo after login.
            WriteTermServices(account, desc);
            if (progress.TryGetValue("userNextDayMissionInfo", out var nextDay))
                desc["userNextDayMissionInfo"] = JsonNode.Parse(nextDay);
            return response;
        }

        if (operation == "GetAchievementList")
        {
            var profileState = JsonNode.Parse(progress["accountInfo"])!.AsObject();
            if (progress.TryGetValue("achievementList", out var achievements) &&
                JsonNode.Parse(achievements)?["progressList"] is JsonArray entries)
                desc["achievement"] = entries.DeepClone();
            if (progress.TryGetValue("nextMissionGroupIDList", out var nextDayGroups))
                desc["nextMissionGroupIDList"] = JsonNode.Parse(nextDayGroups);
            desc["energy"] = ugi["ge"]!.DeepClone();
            desc["maxEnergy"] = ugi["gmaxE"]!.DeepClone();
            desc["energyChargeTime"] = ugi["geCTime"]!.DeepClone();
            desc["coin"] = ugi["gcoin"]!.DeepClone();
            desc["shieldLevel"] = profileState["sLv"]!.DeepClone();
            desc["shieldExp"] = profileState["sExp"]!.DeepClone();
            foreach (var field in new[] { "chaoticStone", "friendshipPoint", "arenaTrophy" })
            {
                desc[field] = profileState[field]!.DeepClone();
            }
            return response;
        }

        if (operation == "Login2")
        {
            if (progress.TryGetValue("userNextDayMissionInfo", out var nextDay))
                desc["userNextDayMissionInfo"] = JsonNode.Parse(nextDay);
            foreach (var field in new[] { AccountGuideService.TipPopupField, AccountGuideService.TipRewardField })
                if (progress.TryGetValue(field, out var guides)) desc[field] = JsonNode.Parse(guides);
            if (themes is not null) PowerSavingThemeResponses.WriteList(desc, themes.Project(account));
            if (lobbyThemes is not null) LobbyThemeResponses.WriteList(desc, lobbyThemes.Project(account));
            if (SpecialEquipmentService.SavedConfirmation(account) is { } confirmation)
                desc[SpecialEquipmentService.ConfirmationField] = confirmation;
            desc["cardContents"] = JsonNode.Parse(progress["cardContents"]);
            if (progress.TryGetValue("swordContents", out var swordContents))
                desc["swordContents"] = JsonNode.Parse(swordContents);
            desc[UniformService.FirstPurchaseField] = UniformService.FirstPriceEligible(account) ? 1 : 0;
            shop?.WriteCounts(desc, account, now);
            ShopResponses.WriteRelay(desc, account);
            ShopResponses.WriteLoyalty(desc, account);
            shop?.WriteMileage(desc, account, now);
            shop?.WriteFirstPurchase(desc, account);
            shop?.WriteEpicGoods(desc);
            if (hiddenStory is not null)
                foreach (var entry in hiddenStory.Overview(account, now)) desc[entry.Key] = entry.Value?.DeepClone();
            return response;
        }


        var profile = JsonNode.Parse(progress["accountInfo"])!.AsObject();
        profile["nick"] = PlayerProfile.EncodedNickname(account);
        profile["llTime"] = now;
        profile["coin"] = ugi["gcoin"]!.DeepClone();
        profile["cash"] = ugi["gcashFree"]!.GetValue<long>() + ugi["gcashPay"]!.GetValue<long>();
        profile["e"] = ugi["ge"]!.DeepClone();
        profile["maxE"] = ugi["gmaxE"]!.DeepClone();
        profile["eCTime"] = ugi["geCTime"]!.DeepClone();
        if (operation == "Login" && cards is not null)
        {
            ComicCardService.ProjectDeckDefaults(profile);
            desc[ComicCardService.CollectionField] = cards.Collection(account);
        }
        if (operation == "Login")
        {
            if (worldEvent is not null) desc["worldEventId"] = worldEvent.CurrentOrNext(now).Id;
            if (progress.TryGetValue("achievementList", out var achievements))
                desc["achievementList"] = JsonNode.Parse(achievements);
            if (progress.TryGetValue("repIconList", out var repIcons))
                desc["repIconList"] = JsonNode.Parse(repIcons);
            if (progress.TryGetValue("iso8Stats", out var iso8Stats))
                desc["stats"] = JsonNode.Parse(iso8Stats);
            UniformCollectionRequests.WriteProgress(desc, account);
            if (progress.TryGetValue(AccountGuideService.GrowthMissionField, out var growthMission))
                desc[AccountGuideService.GrowthMissionField] = JsonNode.Parse(growthMission);
            if (progress.TryGetValue("sagInfo", out var academy))
                desc["sagInfo"] = JsonNode.Parse(academy);
            foreach (var field in new[] { "vip", "fInfo" })
                if (progress.TryGetValue(field, out var saved)) desc[field] = JsonNode.Parse(saved);
            if (missions is not null)
            {
                desc["fInfo"] = missions.DimensionInfo(account, now);
                desc["farmingMaxClearDifficulty"] = missions.DimensionMaxClearDifficulty(account);
            }
            if (dynamicStory is not null) desc["dynamicStoryInfo"] = dynamicStory.Info(account);
            WriteTermServices(account, desc);
            if (epic is not null)
            {
                var collection = EpicQuestService.Collection(account);
                desc["eqcpList"] = collection.Parts;
                desc["eqcrList"] = collection.Claimed;
                desc["eqsrList"] = epic.DeluxeClaims(account);
                var icons = EpicQuestService.SpecialIcons(account);
                if (icons.Count > 0)
                {
                    var existing = desc["repIconList"] as JsonArray ?? new JsonArray();
                    foreach (var icon in icons)
                        if (!existing.Any(value => (int?)value == (int?)icon)) existing.Add(icon!.DeepClone());
                    if (existing.Parent is null) desc["repIconList"] = existing;
                }
            }
            if (dispatch is not null)
            {
                desc["dispatchChapterList"] = dispatch.Assignments(account);
                dispatch.WriteObjectives(account, desc["achievementList"]!.AsObject());
            }
            swords?.ProjectDeckDefaults(profile);
            if (JarvisService.SavedState(account) is { } jarvis) desc[JarvisService.StateField] = jarvis;
            if (emblems is not null && EmblemService.HasSavedState(account))
            {
                desc[EmblemService.StateField] = emblems.Project(account, now);
                desc["nextMidnight"] = EmblemService.NextReset(now);
            }
            desc["unreadMailCount"] = MailboxService.Count(account, now);
            shop?.WriteFirstPurchase(desc, account);
            if (squads is not null) desc[SquadService.Field] = squads.Project(account, now);
            if (progress.TryGetValue("developmentConverterEvent", out var developmentEvent))
                desc["events"]!.AsArray().Add(JsonNode.Parse(developmentEvent));
        }
        desc["accountInfo"] = profile;

        desc["heroList"] = new JsonArray(account.Characters.OrderBy(x => x.CharacterId).Select(character =>
        {
            var value = JsonNode.Parse(character.DetailsJson)!.AsObject();
            value["id"] = character.CharacterId;
            value["lv"] = character.Level;
            value["exp"] = character.Experience;
            return (JsonNode)value;
        }).ToArray());
        if (progress.TryGetValue("costumeInfo", out var costumes))
            desc["costumeInfo"] = JsonNode.Parse(costumes);
        desc["inventory"] = ProjectInventory(account);
        foreach (var field in new[] { "tutorials", "introTutorialSkip", "afterTutorialBranch", "maxis", "stagePlayInfo" })
        {
            desc[field] = field == "stagePlayInfo" ? StoryClearProgress.Project(account) : JsonNode.Parse(progress[field]);
        }
        if (operation == "Login" && desc["stagePlayInfo"] is JsonObject stages)
            battles?.ProjectTodayPlays(account, stages, now);
        return response;
    }

    internal static string Nickname(long accountId) => PlayerProfile.EncodedNickname(accountId, null);

    private static void WriteTermServices(Account account, JsonObject desc)
    {
        var owned = WarPaidEntitlement.TermServices(account);
        if (owned.Count == 0) return;
        var savedIds = owned.OfType<JsonObject>().Select(row => (int?)row["abilityID"]).ToHashSet();
        var defaults = desc["termServiceList"] as JsonArray ?? new JsonArray();
        desc["termServiceList"] = new JsonArray(defaults.Where(row => !savedIds.Contains((int?)row?["abilityID"]))
            .Concat(owned).Select(row => row?.DeepClone()).ToArray());
    }

    private JsonArray ProjectInventory(Account account)
    {
        // The synthetic shop point item replaces the captured token only for
        // accounts with a configured local shop wallet.
        var localShopWallet = shop is not null && account.Balances.Any(row => row.Resource == ShopPoints.Resource);
        var rows = new JsonArray(account.Items.Where(x => !localShopWallet || x.ItemId != ShopPointItem.Id)
            .OrderBy(x => x.InstanceId).Select(item =>
            {
                var value = JsonNode.Parse(item.DetailsJson)!.AsObject();
                value["isn"] = item.InstanceId;
                value["id"] = item.ItemId;
                value["type"] = item.ItemType;
                value["qty"] = item.Quantity;
                return (JsonNode)value;
            }).ToArray());
        if (localShopWallet && ShopPoints.Balance(account) > 0)
            rows.Add(ShopPointItem.Project(account));
        return rows;
    }
}
