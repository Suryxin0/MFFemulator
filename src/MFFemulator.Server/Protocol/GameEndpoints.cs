using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Game.Teams;
using MFFemulator.Game.Characters;
using MFFemulator.Game.WorldBoss;
using MFFemulator.Game.CinematicBattle;
using MFFemulator.Server.Protocol.Alliance;
using MFFemulator.Server.Protocol.TeamBattleArena;
using MFFemulator.Server.Protocol.Timeline;
using MFFemulator.Server.Protocol.Warzone;
using MFFemulator.Server.Protocol.WorldBoss;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace MFFemulator.Server.Protocol;

public static class GameEndpoints
{
    public static void MapGameEndpoints(this WebApplication app)
    {
        app.MapPost("/NM/GetVersion", (StartupResponses responses, MffPacketCodec codec, TimeProvider clock) =>
            Results.Bytes(codec.WriteResponse(
                responses.GetVersion(clock.GetUtcNow().ToUnixTimeSeconds()).ToJsonString(), null, true),
                "application/octet-stream"));
        app.MapPost("/NM/PreLogin", PreLoginAsync);
        app.MapPost("/NM/FF", DispatchAsync);
    }

    private static async Task<IResult> PreLoginAsync(
        AccountAdministration accounts, StartupResponses responses, MffPacketCodec codec,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        try
        {
            var session = await accounts.OpenSelectedGameSessionAsync(cancellationToken);
            var response = responses.PreLogin(session, clock.GetUtcNow().ToUnixTimeSeconds());
            return Results.Bytes(codec.WriteResponse(response.ToJsonString(), null, false), "application/octet-stream");
        }
        catch (InvalidOperationException)
        {
            return Results.Problem("请先在管理网页创建并选择账号。", statusCode: 503);
        }
    }

    private static async Task<IResult> DispatchAsync(
        HttpRequest request, AccountAdministration accounts, StartupResponses responses,
        MffPacketCodec codec, AccountResponses accountResponses, StoryService stories, TeamService teams, SkillService skills, TimeProvider clock,
        ILoggerFactory loggers, HeroGrowthService growth, HeroGrowthResponses growthResponses,
        EquipmentService equipment, EquipmentResponses equipmentResponses,
        HeroTypeService heroTypes, HeroTypeResponses typeResponses,
        HigherGrowthService higher, HigherGrowthResponses higherResponses, Iso8Service iso8Service,
        ItemUseDispatcher itemUse, InventoryCapacityService inventoryCapacity, LobbyThemeService lobbyThemes, HeroAwakeningService awakening,
        UniformService uniforms, UruService uruService, ArtifactService artifacts, SpecialEquipmentService specialEquipment,
        ComicCardService cards, SwordService swords, JarvisService jarvis, EmblemService emblems,
        SharedInventoryDispatcher sharedInventory, MailboxService mailbox, MailboxResponses mailResponses, AgentService agent,
        SquadService squads, CraftingRequests craftingRequests, DispatchHandler dispatch, AccountGuideService guides, ShopResponses shop,
        WarResponses war, TeamRosterService roster, PowerSavingThemeService themes, DynamicStoryService dynamicStory,
        RiftStoneRequests riftStones, WorldBossRequests worldBoss, WorldBossService worldBossService,
        ShadowlandRequests shadowland, ZombieSurvivalRequests zombie, CinematicBattleRequests cinematic, CinematicBattleService cinematicBattle,
        SpecialIconRequests specialIcons, StageCollectionRequests stageCollection, HeroAddonRequests heroAddon,
        UniformCollectionRequests uniformCollections, PlayerProfileRequests playerProfile, FriendshipRequests friendship,
        AllianceRequests alliance, TeamBattleArenaRequests teamBattleArena, TimelineRequests timeline, WarzoneRequests warzone,
        HeroStrengthRequests heroStrength, PopularityRankRequests popularityRanks,
        DailyAchievementRequests dailyAchievements, SessionActivityRequests sessionActivities, GuidedTaskRequests guidedTasks, PassRequests passes,
        GiantBossRequests giantBoss, TimedActivityRequests timedActivities, EventDiceRequests eventDice,
        CancellationToken cancellationToken)
    {
        var logger = loggers.CreateLogger("MFFemulator.GameProtocol");
        string? operation = null;
        long? accountId = null;
        var knownHandler = false;
        try
        {
            var packet = await ReadBinaryPartAsync(request, cancellationToken);
            var frame = codec.ReadFrame(packet);
            var session = await accounts.ResolveGameSessionAsync(frame.SessionToken, cancellationToken);
            if (session is null && frame.SessionToken != MffPacketCodec.EmptySessionToken && frame.SessionToken.Length != 0)
            {
                return Results.StatusCode(401);
            }

            var decoded = codec.ReadRequest(frame, session?.PacketKey);
            operation = decoded.Operation;
            accountId = session?.Binding.AccountId;
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            logger.LogInformation("Game operation {Operation}, account {AccountId}", decoded.Operation, session?.Binding.AccountId);
            switch (decoded.Operation)
            {
                case "SaveOption" when session is not null:
                    knownHandler = true;
                    var savedOptions = await playerProfile.SaveOptionsAsync(session.Binding, decoded.GetParameters(), cancellationToken);
                    if (savedOptions is not null)
                        return Results.Bytes(codec.WriteResponse(savedOptions.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "ListBuddy" or "ListReqBuddy" or "ListSuggestionBuddy" or "SearchUID" or "ReqBuddy" or "ReqBuddyAll" or "GiveBuddyPoint" or "GetBuddyPoint"
                    or "AcceptBuddy" or "AcceptBuddyAll" or "DeleteBuddy" or "ViewBuddyInfo" when session is not null:
                    knownHandler = true;
                    var friendReply = await friendship.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken);
                    if (friendReply is not null)
                        return Results.Bytes(codec.WriteResponse(friendReply.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetTeamBattleArenaInfo" or "SaveTeamBattleArenaDeck" or "MatchingTeamBattleArena" or "StartTeamBattleArena" or
                    "FinishTeamBattleArena" or "GetTeamBattleArenaRanking" or "GetTeamBattleArenaHistory" when session is not null:
                    knownHandler = true;
                    var arenaReply = await teamBattleArena.HandleAsync(session.Binding, decoded.Operation,
                        decoded.GetParameters(), cancellationToken);
                    if (arenaReply is not null)
                        return Results.Bytes(codec.WriteResponse(arenaReply.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetArenaInfo" or "GetArenaRankList" or "GetArenaOpponentInfo" or "GetArenaHistory" or
                    "GetArenaBuddyRankList" or "GetArenaAllianceRankList" or "RenewalMatchingArena" or "RenewalStartArena" or
                    "GetArenaCheerHistory" or "GetArenaBuffPoint" or "ArenaBuffShopGetInfo" or
                    "RenewalFinishArena" or "RechargeArenaKey" when session is not null:
                    knownHandler = true;
                    var timelineReply = await timeline.HandleAsync(session.Binding, decoded.Operation,
                        decoded.GetParameters(), cancellationToken);
                    if (timelineReply is not null)
                        return Results.Bytes(codec.WriteResponse(timelineReply.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case var allianceOperation when session is not null && AllianceRequests.Handles(allianceOperation):
                    knownHandler = true;
                    var allianceReply = await alliance.HandleAsync(session.Binding, allianceOperation, decoded.GetParameters(), cancellationToken);
                    if (allianceReply is not null)
                        return Results.Bytes(codec.WriteResponse(allianceReply.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "ExchangeInfo" when session is not null:
                    var craftingAccount = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (craftingAccount is null) return Results.StatusCode(401);
                    var machineReply = craftingRequests.Info(craftingAccount, now);
                    return Results.Bytes(codec.WriteResponse(machineReply.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                case "UpgradeShieldMachine" or "ExchangeItem" or "DementionStoreInfo" or "EnterDimensionShop"
                    or "BuyShieldGoods" or "ChangeShieldGoodsList" or "DispatchHeroes" or "DispatchRewardGet" when session is not null:
                    knownHandler = true;
                    var machineFields = decoded.GetParameters();
                    var machineResult = DispatchHandler.Handles(decoded.Operation, machineFields)
                        ? await dispatch.HandleAsync(session.Binding, decoded.Operation, machineFields, cancellationToken)
                        : await craftingRequests.HandleAsync(session.Binding, decoded.Operation, machineFields, cancellationToken);
                    if (machineResult is not null)
                        return Results.Bytes(codec.WriteResponse(machineResult.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetSquadCollectionAchieveReward" or "ChangeSquadCollectionOption" or "LevelUpSquadCollectionOption"
                    or "UpgradeSquadCollection" when session is not null:
                    knownHandler = true;
                    var squadParameters = decoded.GetParameters();
                    if (SquadRequests.Parse(decoded.Operation, squadParameters) is { } squadAction &&
                        await squads.ExecuteAsync(session.Binding, decoded.Operation, MutationFingerprint.For(squadParameters),
                            squadAction, SquadRequests.Project, cancellationToken) is { } squadReply)
                        return Results.Bytes(codec.WriteResponse(squadReply.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetCharacterEmblemInfo" when session is not null:
                    var emblemAccount = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (emblemAccount is null) return Results.StatusCode(401);
                    return Results.Bytes(codec.WriteResponse(emblems.ReadResponse(emblemAccount, now).ToJsonString(),
                        session.PacketKey, false), "application/octet-stream");
                case "GetMailList" when session is not null:
                    if (await timeline.CloseWeekAsync(session.Binding, cancellationToken) is null) return Results.StatusCode(401);
                    var mailListReply = await alliance.MailAfterWeeklyResetAsync(session.Binding, mailResponses.List, cancellationToken);
                    if (mailListReply is null) return Results.StatusCode(401);
                    return Results.Bytes(codec.WriteResponse(mailListReply.ToJsonString(),
                        session.PacketKey, false), "application/octet-stream");
                case "AcquireMailItem" or "AcquireMailItems" when session is not null:
                    knownHandler = true;
                    var mailParameters = decoded.GetParameters();
                    var mailFingerprint = MutationFingerprint.For(mailParameters);
                    JsonObject? mailReply = null;
                    if (decoded.Operation == "AcquireMailItem" && MailboxResponses.ReadSingle(mailParameters) is { } receive)
                        mailReply = await mailbox.ReceiveAsync(session.Binding, mailFingerprint, receive, mailResponses.Single,
                            dynamicStory.ClaimPurchasedExtras, cancellationToken);
                    if (decoded.Operation == "AcquireMailItems" && MailboxResponses.ReadBatch(mailParameters) is { } receiveAll)
                        mailReply = await mailbox.ReceiveAllAsync(session.Binding, mailFingerprint, receiveAll, mailResponses.Batch, cancellationToken);
                    if (mailReply is not null)
                        return Results.Bytes(codec.WriteResponse(mailReply.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "MakeEmblem" or "LevelUpEmblem" or "GetEmblemCollectionReward" or "GetEmblemSupportSlotReward"
                    when session is not null:
                    knownHandler = true;
                    var emblemParameters = decoded.GetParameters();
                    var emblemAction = EmblemRequests.Parse(decoded.Operation, emblemParameters);
                    var emblemResult = emblemAction is null ? null : await emblems.ExecuteAsync(session.Binding,
                        decoded.Operation, MutationFingerprint.For(emblemParameters), emblemAction, cancellationToken);
                    if (emblemResult is not null)
                        return Results.Bytes(codec.WriteResponse(emblemResult.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetAgentLevelRank" when session is not null:
                    var agentRanks = await accounts.ReadAgentRanksAsync(cancellationToken);
                    var ranksReply = AgentRequests.ProjectRanks(agentRanks, session.Binding.AccountId, now);
                    return Results.Bytes(codec.WriteResponse(ranksReply.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                case "SelectAgentSkill" or "ResetAgentSkill" or "UpgradeAgentEnchantEXP" when session is not null:
                    knownHandler = true;
                    var agentParameters = decoded.GetParameters();
                    if (AgentRequests.Parse(decoded.Operation, agentParameters) is { } agentAction &&
                        await agent.ExecuteAsync(session.Binding, decoded.Operation, MutationFingerprint.For(agentParameters),
                            agentAction, AgentRequests.Project, cancellationToken) is { } agentReply)
                        return Results.Bytes(codec.WriteResponse(agentReply.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "SelectGrowthMission" or "GetGrowthMissionAchievementReward" or "GetGuideTipReward"
                    or "CheckSpecificAchievement" or "GetShieldAcademyGuideMissionReward" when session is not null:
                    knownHandler = true;
                    if (await guidedTasks.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(),
                            cancellationToken) is { } guidedReply)
                        return Results.Bytes(codec.WriteResponse(guidedReply.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "PopUpGrowthMission" or "GetGuideTipPopUp" when session is not null:
                    knownHandler = true;
                    GuidePopupProgress? popup;
                    if (decoded.Operation == "PopUpGrowthMission")
                    {
                        var initial = responses.Copy("Login", now)["desc"]![AccountGuideService.GrowthMissionField]!.DeepClone();
                        popup = await guides.AcknowledgeGrowthMissionAsync(session.Binding,
                            initial.AsObject(), cancellationToken);
                    }
                    else
                    {
                        var tips = TutorialRequests.ReadTipIds(decoded.GetParameters());
                        popup = tips is null ? null : await guides.AcknowledgeTipsAsync(session.Binding, tips, cancellationToken);
                    }
                    if (popup is not null)
                        return Results.Bytes(codec.WriteResponse(TutorialRequests.Project(popup).ToJsonString(),
                            session.PacketKey, false), "application/octet-stream");
                    break;
                case "FinishTutorial" when session is not null &&
                    TutorialRequests.TryReadId(decoded.GetParameters(), out var tutorial):
                    // The squad tutorial has two EndTutorial actions. The first
                    // success clears PlayStep, so the last action sends NONE (0).
                    if (tutorial == 0)
                    {
                        var tutorialAccount = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                        if (tutorialAccount is null) return Results.StatusCode(401);
                        var currentTutorials = AccountGuideService.Read(tutorialAccount, now);
                        return Results.Bytes(codec.WriteResponse(TutorialRequests.Project(currentTutorials).ToJsonString(),
                            session.PacketKey, false), "application/octet-stream");
                    }
                    knownHandler = true;
                    if (!guides.CanComplete(tutorial))
                    {
                        logger.LogWarning("Tutorial {TutorialId} is absent from the active tutorial catalog", tutorial);
                        break;
                    }
                    if (await guides.FinishAsync(session.Binding, tutorial, cancellationToken) is { } tutorialResult)
                        return Results.Bytes(codec.WriteResponse(TutorialRequests.Project(tutorialResult).ToJsonString(),
                            session.PacketKey, false), "application/octet-stream");
                    break;
                case "TeamBuffDataLockUnLock" or "SaveTeamBuffPreset" or "UpgradeTeamBuffItem" or "ChangeTeamBuffOption"
                    or "BreakTeamBuffData" when session is not null:
                    knownHandler = true;
                    var jarvisParameters = decoded.GetParameters();
                    var jarvisAction = JarvisRequests.Parse(decoded.Operation, jarvisParameters);
                    var jarvisResult = jarvisAction is null ? null : await jarvis.ExecuteAsync(session.Binding,
                        decoded.Operation, MutationFingerprint.For(jarvisParameters), jarvisAction, cancellationToken);
                    if (jarvisResult is not null)
                        return Results.Bytes(codec.WriteResponse(jarvisResult.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "EnchantSword" or "BatchEnchantSword" or "EnchantSwordUndo" or "ConvertSpecialSword" or "BatchConvertSpecialSword"
                    or "ChangeSwordOption" or "EquipSword" or "UnequipSword" or "DisassembleSword" when session is not null:
                    knownHandler = true;
                    var swordParameters = decoded.GetParameters();
                    var swordAction = SwordRequests.Parse(decoded.Operation, swordParameters);
                    var swordResult = swordAction is null ? null : await swords.ExecuteAsync(session.Binding,
                        decoded.Operation, MutationFingerprint.For(swordParameters), swordAction, cancellationToken);
                    if (swordResult is not null)
                        return Results.Bytes(codec.WriteResponse(swordResult.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "UnlockCardDeck" or "EquipCard" or "UnequipCard" or "SaveCardContents" or "CardBookComplete"
                    or "CardUpgrade" or "CardQuickUpgrade" or "CardBatchUpgrade" or "ConvertQuality" or "AwakenCard"
                    or "ConvertAwakenQuality" when session is not null:
                    knownHandler = true;
                    var cardParameters = decoded.GetParameters();
                    var cardAction = ComicCardRequests.Parse(decoded.Operation, cardParameters);
                    var cardResult = cardAction is null ? null : await cards.ExecuteAsync(session.Binding, decoded.Operation,
                        MutationFingerprint.For(cardParameters), cardAction, cancellationToken);
                    if (cardResult is not null)
                        return Results.Bytes(codec.WriteResponse(cardResult.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "UnequipSpecialEquipment" or "UnlockSpecialEquipmentSlot" or "SaveSpecialEquipmentContentsInfo"
                    or "EnchantSpecialEquipment" or "ChangeSpecialEquipmentOption" or "AwakenSpecialEquipment" when session is not null:
                    knownHandler = true;
                    var specialParameters = decoded.GetParameters();
                    var specialAction = SpecialEquipmentRequests.Parse(decoded.Operation, specialParameters);
                    var specialResult = specialAction is null ? null : await specialEquipment.ExecuteAsync(session.Binding,
                        decoded.Operation, MutationFingerprint.For(specialParameters), specialAction, cancellationToken);
                    if (specialResult is not null)
                        return Results.Bytes(codec.WriteResponse(specialResult.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "UnequipArtifact" or "EnchantArtifact" or "ChangeArtifactOption" or "DisassembleArtifact" when session is not null:
                    knownHandler = true;
                    var artifact = await artifacts.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken);
                    if (artifact is not null)
                        return Results.Bytes(codec.WriteResponse(artifact.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "EquipUru" or "UnequipUru" or "AMPUru" or "AwakenUru" or "AwakenEquipUru"
                    or "AutoComposeUru" or "BatchComposeUru" or "ComposeEquipUru" when session is not null:
                    knownHandler = true;
                    var uru = await uruService.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken);
                    if (uru is not null)
                        return Results.Bytes(codec.WriteResponse(uru.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetGoodsList" or "GetShieldLevelUpInfo" when session is not null:
                    var shopAccount = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (shopAccount is null) return Results.StatusCode(401);
                    return Results.Bytes(codec.WriteResponse(shop.Catalogue(shopAccount, now,
                            decoded.GetParameters().GetValueOrDefault("shopVersion")).ToJsonString(), session.PacketKey, true),
                        "application/octet-stream");
                case "GetFarmingInfo" when session is not null:
                    var supportAccount = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (supportAccount is null) return Results.StatusCode(401);
                    return Results.Bytes(codec.WriteResponse(war.FarmingInfo(supportAccount, now).ToJsonString(),
                        session.PacketKey, false), "application/octet-stream");
                case "GetPowerSavingThemeList" when session is not null:
                    var themeAccount = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (themeAccount is null) return Results.StatusCode(401);
                    return Results.Bytes(codec.WriteResponse(PowerSavingThemeResponses.List(themes.Project(themeAccount), now)
                        .ToJsonString(), session.PacketKey, false), "application/octet-stream");
                case "SetPowerSavingTheme" when session is not null:
                    knownHandler = true;
                    var themeParameters = decoded.GetParameters();
                    if (int.TryParse(themeParameters.GetValueOrDefault("themeID"), out var themeId) &&
                        await themes.SelectAsync(session.Binding, themeId, themeParameters.ContainsKey("cKey")
                                ? MutationFingerprint.For(themeParameters) : null,
                            PowerSavingThemeResponses.Change, cancellationToken) is { } selection)
                        return Results.Bytes(codec.WriteResponse(selection.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "GetDynamicStoryInfo" when session is not null:
                    var dynamicAccount = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (dynamicAccount is null) return Results.StatusCode(401);
                    var dynamicReply = dynamicStory.HasLegacyExtras(dynamicAccount, now)
                        ? await dynamicStory.RecoverLegacyExtrasAsync(session.Binding, war.DynamicInfo, cancellationToken)
                        : war.DynamicInfo(dynamicAccount, now);
                    if (dynamicReply is null) return Results.StatusCode(401);
                    return Results.Bytes(codec.WriteResponse(dynamicReply.ToJsonString(),
                        session.PacketKey, false), "application/octet-stream");
                case "EnhancedHeroScoreList" when session is not null:
                    var scoreList = await dispatch.ScoresAsync(session.Binding, now, cancellationToken);
                    if (scoreList is null) return Results.StatusCode(401);
                    return Results.Bytes(codec.WriteResponse(scoreList.ToJsonString(), session.PacketKey, false),
                        "application/octet-stream");
                case "GetStoryHiddenList" or "GetStoryHiddenInfo" when session is not null:
                    knownHandler = true;
                    var hiddenAccount = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (hiddenAccount is null) return Results.StatusCode(401);
                    var hiddenId = decoded.Operation == "GetStoryHiddenInfo"
                        ? decoded.GetParameters().GetValueOrDefault("hdHash", "") : null;
                    if (war.HiddenStoryInfo(hiddenAccount, hiddenId, now) is { } hiddenInfo)
                        return Results.Bytes(codec.WriteResponse(hiddenInfo.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "GetChatLoginHash" or "GetWorldRaidMultiInfo" or "UpdateDeckWorldRaidMulti" or "GetWorldRaidMultiServerlist" or
                    "StartWorldRaidMulti" or "FinishWorldRaidMulti" when session is not null:
                    knownHandler = true;
                    if (await giantBoss.HandleAsync(decoded.Operation, session.Binding, decoded.GetParameters(), now, cancellationToken) is { } raidLobby)
                        return Results.Bytes(codec.WriteResponse(raidLobby.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetBossRaidInfo" or "EnterBossRaid" or "ChangeBossRaidDeck" or "StartWorldBossRaid" or
                    "FinishWorldBossRaid" or "GetBossRaidPracticeResult" or "ContinueBossRaid" or "CompleteBossRaidAchievement" or
                    "ChangeDailyBossRaid" or "ViewWorldBossRaidRank" or "GetWorldBossBonusReward" or "UsedHeroRank"
                    when session is not null && (decoded.Operation != "UsedHeroRank" ||
                        decoded.GetParameters().GetValueOrDefault("rankType") is "3" or "4"):
                    knownHandler = true;
                    if (await worldBoss.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken) is { } boss)
                        return Results.Bytes(codec.WriteResponse(boss.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetCollectionInfo" or "GetCollectionReward" or "ConvertCollection" or
                    "GetCollectionTokenInfo" or "GetCollectionTokenReward" when session is not null:
                    knownHandler = true;
                    if (await stageCollection.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken) is { } collection)
                        return Results.Bytes(codec.WriteResponse(collection.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetShadowLandInfo" or "GetShadowLandStage" when session is not null:
                    knownHandler = true;
                    var shadowAccount = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (shadowAccount is null) return Results.StatusCode(401);
                    var shadowInfo = decoded.Operation == "GetShadowLandInfo" ? shadowland.Info(shadowAccount, now) :
                        WarFields.Number(decoded.GetParameters(), "floor", out var shadowFloor)
                            ? await shadowland.StageAsync(session.Binding, shadowAccount, shadowFloor, now, cancellationToken) : null;
                    if (shadowInfo is not null)
                        return Results.Bytes(codec.WriteResponse(shadowInfo.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "StartShadowLand" or "FinishShadowLand" or "StartShadowLandChallenge" or "FinishShadowLandChallenge" or
                    "SkipShadowLand" or "ResetHeroShadowLand" or "StartShadowLandInfinite" or "FinishShadowLandInfinite" or
                    "ChangeShadowLandInfiniteStage" when session is not null:
                    knownHandler = true;
                    if (await shadowland.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken) is { } shadow)
                        return Results.Bytes(codec.WriteResponse(shadow.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "ZombieSurvivalInfo" or "ZombieSurvivalRankList" or "ZombieSurvivalRankUserInfo" or "StartZombieSurvival" or
                    "FinishZombieSurvival" or "GetZombieSurvivalAchievementRewardAll" when session is not null:
                    knownHandler = true;
                    if (await zombie.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken) is { } survival)
                        return Results.Bytes(codec.WriteResponse(survival.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetCinematicBattleInfo" or "EnterCinematicBattle" or "StartCinematicBattle" or "FinishCinematicBattle" or
                    "ViewCinematicBattleRank" when session is not null:
                    knownHandler = true;
                    if (await cinematic.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken) is { } film)
                        return Results.Bytes(codec.WriteResponse(film.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "StartStages" or "FinishStages" or "GetFarmingMissionReward" or "ChangeFarmingRewardHero" or
                    "CombineStoryReward" or "ComposeStoryShard" or
                    "OpenStoryHidden" or "StartStoryHidden" or "FinishStoryHidden" or "GetStoryHiddenDailyReward" or
                    "StartDynamicStoryEpisode" or "FinishDynamicStoryEpisode" or
                    "StartEpicQuest" or "ResearchEpicQuest" or "ClaimEpicQuestRewards" or
                    "GetEpicQuestCollectionReward" or "GetEpicQuestAdditionalReward" or
                    "GetEpicQuestAdditionalRewardAll" or "GetAdditionalHero" when session is not null:
                    knownHandler = true;
                    var warReply = await war.HandleAsync(session.Binding, decoded.Operation,
                        decoded.GetParameters(), cancellationToken);
                    if (warReply is not null)
                    {
                        if (decoded.Operation == "GetFarmingMissionReward" && warReply["desc"] is JsonObject farming &&
                            await accounts.LoadGameAccountAsync(session.Binding, cancellationToken) is { } current)
                            dailyAchievements.WriteDimensionRewardProgress(farming, current, clock.GetUtcNow().ToUnixTimeSeconds());
                        return Results.Bytes(codec.WriteResponse(warReply.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    }
                    break;
                case "GetWarZoneInfo" or "SaveWarZoneDeck" or "GetWarZoneGoodsList" or
                    "GetWarZoneFriendOpponentList" or "GetWarZoneAllianceOpponentList" or
                    "GetWarZoneOpponentInfo" or "GetWarZoneFriendlyMatchInfo" or
                    "MatchingWarZone" or "StartWarZone" or "FinishWarZone" or "GiveUpWarZone" or "GetWarZoneRankingList" or
                    "GetWarZoneBattleHistory" or "GetWarZonePassReward" or "GetWarZonePassRewardAll" when session is not null:
                    knownHandler = true;
                    var warzoneReply = await warzone.HandleAsync(session.Binding, decoded.Operation,
                        decoded.GetParameters(), now, cancellationToken);
                    if (warzoneReply is not null)
                        return Results.Bytes(codec.WriteResponse(warzoneReply.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetRotationGoodsList" when session is not null:
                    return Results.Bytes(codec.WriteResponse(ShopResponses.Rotation(now).ToJsonString(), session.PacketKey, false),
                        "application/octet-stream");
                case "RegisterCostumeCollection" or "GetCostumeCollectionCompleteReward" when session is not null:
                    knownHandler = true;
                    if (await uniformCollections.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken) is { } collectionResult)
                        return Results.Bytes(codec.WriteResponse(collectionResult.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "EquipCostume" or "UpgradeCostume" or "ChangeCostumeOption" when session is not null:
                case "BuyGoods" when session is not null && uniforms.IsUniformGoods(decoded.GetParameters()):
                    knownHandler = true;
                    if (session is null) break;
                    var uniform = await uniforms.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken);
                    if (uniform is not null)
                        return Results.Bytes(codec.WriteResponse(uniform.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "BuyGoods" when session is not null:
                    knownHandler = true;
                    if (await shop.BuyAsync(session.Binding, decoded.GetParameters(), cancellationToken) is { } purchase)
                        return Results.Bytes(codec.WriteResponse(purchase.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "GetTermServiceReward" when session is not null:
                    knownHandler = true;
                    if (await shop.ClaimTermRewardAsync(session.Binding, decoded.GetParameters(), cancellationToken) is { } termReward)
                        return Results.Bytes(codec.WriteResponse(termReward.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "GetFirstPurchaseReward" when session is not null:
                    knownHandler = true;
                    if (await shop.ClaimFirstPurchaseAsync(session.Binding, cancellationToken) is { } firstPurchase)
                        return Results.Bytes(codec.WriteResponse(firstPurchase.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "SetLobbyTheme" when session is not null:
                    knownHandler = true;
                    var themeFields = decoded.GetParameters();
                    if (int.TryParse(themeFields.GetValueOrDefault("lobbyThemeID"), out var lobbyThemeId) &&
                        await lobbyThemes.SelectAsync(session.Binding, lobbyThemeId,
                            themeFields.ContainsKey("cKey") ? MutationFingerprint.For(themeFields) : null,
                            LobbyThemeResponses.Change, cancellationToken) is { } selectedTheme)
                        return Results.Bytes(codec.WriteResponse(selectedTheme.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "ExpandInventory" when session is not null:
                    knownHandler = true;
                    var capacityFields = decoded.GetParameters();
                    var expanded = await inventoryCapacity.ExpandAsync(session.Binding,
                        capacityFields.ContainsKey("cKey") ? MutationFingerprint.For(capacityFields) : null,
                        cancellationToken);
                    if (expanded is not null)
                        return Results.Bytes(codec.WriteResponse(expanded.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "ItemLockAndUnLock" or "SellSeveralItems" or "ConvertItem" when session is not null:
                    var inventoryParameters = decoded.GetParameters();
                    if (Iso8InventoryRequests.Parse(decoded.Operation, inventoryParameters) is not { } action) break;
                    knownHandler = true;
                    var inventoryChange = await sharedInventory.ExecuteAsync(session.Binding, decoded.Operation,
                        inventoryParameters, action, cancellationToken);
                    if (inventoryChange is not null)
                        return Results.Bytes(codec.WriteResponse(inventoryChange.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "UsedHeroRank" or "GetCostumeRank" when session is not null &&
                    PopularityRankRequests.Handles(decoded.Operation, decoded.GetParameters()):
                    knownHandler = true;
                    var popularity = await popularityRanks.HandleAsync(session.Binding, decoded.Operation,
                        decoded.GetParameters(), now, cancellationToken);
                    if (popularity is not null)
                        return Results.Bytes(codec.WriteResponse(popularity.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "UnlockIsoDeck" or "ChangeISODeck" or "ChangeISOSet" or "UnequipISO8"
                    or "EnchantISO8" or "CombineISO8" or "CombineISO8Multi" or "AllCombineISO8"
                    or "AwakenISO8" or "AwakenDirectISO8" or "ChangeOptionISO8":
                    knownHandler = true;
                    if (session is null) break;
                    var iso = await iso8Service.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken);
                    if (iso is not null)
                        return Results.Bytes(codec.WriteResponse(iso.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "T2UpgradeHeroMap" or "T2DisassembleHeroMap" or "AutoComposeRankupItem" when session is not null:
                    knownHandler = true;
                    var stoneChange = await riftStones.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken);
                    if (stoneChange is not null)
                        return Results.Bytes(codec.WriteResponse(stoneChange.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "OpenHeroPotential" or "UpgradeHeroPotential" or "PHUseHeroMap" or "T2UseHeroMap" or "UpgradeHeroTier" when session is not null:
                    knownHandler = true;
                    var advanced = await higher.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken);
                    if (advanced is not null)
                        return Results.Bytes(codec.WriteResponse(higherResponses.Project(advanced).ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case HeroAwakeningService.Unlock or HeroAwakeningService.Enhance or HeroAwakeningService.Transcend when session is not null:
                    knownHandler = true;
                    var awakened = await awakening.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken);
                    if (awakened is not null)
                        return Results.Bytes(codec.WriteResponse(higherResponses.Project(awakened).ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "OpenHeroAddon" or "EnchantHeroAddon" or "RankUpHeroAddon"
                    or "SelectAddonStat" or "SelectAddonSkill" or "ResetAddonPoint" when session is not null:
                    knownHandler = true;
                    if (await heroAddon.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken) is { } upgradedAddon)
                        return Results.Bytes(codec.WriteResponse(upgradedAddon.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "ConvertHeroAttributeEnchantKit" or "AutoConvertHeroAttributeEnchantKit"
                    or "DisassembleHeroAttributeEnchantMaterial" when session is not null:
                    knownHandler = true;
                    if (await HeroTypeMaterialRequests.HandleAsync(heroTypes, session.Binding, decoded.Operation,
                        decoded.GetParameters(), cancellationToken) is { } convertedMaterials)
                        return Results.Bytes(codec.WriteResponse(convertedMaterials.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "EnchantHeroAttribute":
                    knownHandler = true;
                    if (session is null) break;
                    var typed = await heroTypes.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken);
                    if (typed is not null)
                        return Results.Bytes(codec.WriteResponse(typeResponses.Project(typed).ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "EnchantEquipment" or "AutoEnchantEquipment" or "ChangeEquipmentOption" when session is not null:
                    knownHandler = true;
                    var equipped = await equipment.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken);
                    if (equipped is not null)
                        return Results.Bytes(codec.WriteResponse(equipmentResponses.Project(equipped).ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "SetRepIcon" or "UseItem" when session is not null &&
                    (decoded.Operation == "SetRepIcon" || decoded.GetParameters().GetValueOrDefault("itemType") == "324"):
                    knownHandler = true;
                    if (await specialIcons.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken) is { } icon)
                        return Results.Bytes(codec.WriteResponse(icon.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "UseItem" when session is not null:
                    var useFields = decoded.GetParameters();
                    if (war.IsSweep(useFields))
                    {
                        knownHandler = true;
                        var sweep = await war.HandleAsync(session.Binding, decoded.Operation, useFields, cancellationToken);
                        if (sweep is not null)
                            return Results.Bytes(codec.WriteResponse(sweep.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                        break;
                    }
                    var use = await itemUse.DispatchAsync(session.Binding, useFields, cancellationToken);
                    knownHandler = use.Handled;
                    if (use.Response is not null)
                        return Results.Bytes(codec.WriteResponse(use.Response.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "EvolveHeroMulti" or "AwakenHeroMulti" when session is not null:
                    knownHandler = true;
                    var growthParameters = decoded.GetParameters();
                    var grown = await growth.HandleAsync(session.Binding, decoded.Operation, growthParameters, cancellationToken);
                    if (grown is not null)
                        return Results.Bytes(codec.WriteResponse(growthResponses.Project(grown).ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "GetHeroExpBounsRateList" when session is not null:
                    return Results.Bytes(codec.WriteResponse(growthResponses.BonusRates(now).ToJsonString(),
                        session.PacketKey, false), "application/octet-stream");
                case "EnhanceSkill" when session is not null:
                    knownHandler = true;
                    var skill = await skills.EnhanceAsync(session.Binding, decoded.GetParameters(), cancellationToken);
                    if (skill is not null)
                        return Results.Bytes(codec.WriteResponse(skill.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "ChangeDeck" when session is not null:
                    knownHandler = true;
                    var deck = await teams.ChangeDeckAsync(session.Binding, decoded.GetParameters(), cancellationToken);
                    if (deck is not null)
                        return Results.Bytes(codec.WriteResponse(deck.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "UnlockDeck" or "EquipStrikerSlot" or "SetRepHero" when session is not null:
                    knownHandler = true;
                    var rosterFields = decoded.GetParameters();
                    if (TeamRosterRequests.Parse(decoded.Operation, rosterFields) is { } rosterAction)
                    {
                        var rosterKey = rosterFields.ContainsKey("cKey") ? MutationFingerprint.For(rosterFields) : null;
                        var rosterReply = await roster.ExecuteAsync(session.Binding, rosterAction, rosterKey,
                            TeamRosterRequests.Project, cancellationToken);
                        if (rosterReply is not null)
                            return Results.Bytes(codec.WriteResponse(rosterReply.ToJsonString(), session.PacketKey, false),
                                "application/octet-stream");
                    }
                    break;
                case "GetStoryInfo" or "StartStory" or "FinishStory" when session is not null:
                    knownHandler = true;
                    var story = await stories.HandleAsync(session.Binding, decoded.Operation,
                        decoded.GetParameters(), cancellationToken);
                    if (story is not null)
                        return Results.Bytes(codec.WriteResponse(story.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "GetAchievementReward" or "GetAchievementDailyRewardAll" or "GetAchievementCategoryRewardAll" or
                    "GetAchievementLevelReward" when session is not null:
                    knownHandler = true;
                    var achievementFields = decoded.GetParameters();
                    var achievementClaim = decoded.Operation == "GetAchievementReward"
                        ? await timedActivities.HandleAsync(session.Binding, decoded.Operation, achievementFields, cancellationToken)
                        : null;
                    achievementClaim ??= await dailyAchievements.HandleAsync(session.Binding, decoded.Operation, achievementFields,
                        cancellationToken);
                    if (achievementClaim is not null)
                        return Results.Bytes(codec.WriteResponse(achievementClaim.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetEventAchievementRewardAll" or "GetWorldBossEventMissionReward" when session is not null:
                    knownHandler = true;
                    var activityClaim = await timedActivities.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(),
                        cancellationToken);
                    if (activityClaim is not null)
                        return Results.Bytes(codec.WriteResponse(activityClaim.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetEventDiceGameInfo" when session is not null:
                    knownHandler = true;
                    var dice = await eventDice.HandleAsync(session.Binding, decoded.GetParameters(), now, cancellationToken);
                    if (dice is not null)
                        return Results.Bytes(codec.WriteResponse(dice.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "GetFuturePassInfo" or "BuyFuturePassStep" or "GetFuturePassReward" or "GetFuturePassRewardAll" or
                    "GetWeeklyPassInfo" or "GetWeeklyPassStepReward" or "GetWeeklyPassAchievementReward" when session is not null:
                    knownHandler = true;
                    var pass = await passes.HandleAsync(session.Binding, decoded.Operation, decoded.GetParameters(), now, cancellationToken);
                    if (pass is not null)
                        return Results.Bytes(codec.WriteResponse(pass.ToJsonString(), session.PacketKey, false), "application/octet-stream");
                    break;
                case "AttendanceInfo" or "GetAttendanceDirectReward" or "StartQuiz" or "GetQuizReward" when session is not null:
                    knownHandler = true;
                    var activity = decoded.Operation switch
                    {
                        "AttendanceInfo" => await sessionActivities.AttendanceAsync(session.Binding, cancellationToken),
                        "GetAttendanceDirectReward" => await sessionActivities.DirectRewardAsync(session.Binding,
                            decoded.GetParameters(), cancellationToken),
                        _ => await sessionActivities.QuizAsync(session.Binding, decoded.Operation, decoded.GetParameters(), cancellationToken),
                    };
                    if (activity is not null)
                        return Results.Bytes(codec.WriteResponse(activity.ToJsonString(), session.PacketKey, false),
                            "application/octet-stream");
                    break;
                case "GetAttendanceDirectInfo" when session is not null:
                    var attendanceAccount = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (attendanceAccount is null) return Results.StatusCode(401);
                    var info = sessionActivities.DirectInfo(attendanceAccount, now);
                    return Results.Bytes(codec.WriteResponse(info.ToJsonString(), session.PacketKey, false),
                        "application/octet-stream");
                case "Login" or "Login2" or "SyncData" or "RenewData" or "ViewEnhancedHeroRank" or "GetAchievementList" when session is not null:
                    var account = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (account is null) return Results.StatusCode(401);
                    if (decoded.Operation == "Login" &&
                        await timedActivities.RecordLoginAsync(account, session.Binding, now, cancellationToken))
                    {
                        account = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                        if (account is null) return Results.StatusCode(401);
                    }
                    var login = accountResponses.Project(decoded.Operation, account, now, decoded.GetParameters());
                    var loginDesc = login["desc"]!.AsObject();
                    sessionActivities.WriteProgress(decoded.Operation, loginDesc, account, now);
                    passes.WriteProgress(decoded.Operation, loginDesc, account, now);
                    if (decoded.Operation == "ViewEnhancedHeroRank")
                        await heroStrength.ProjectAsync(loginDesc, account, decoded.GetParameters(), cancellationToken);
                    if (decoded.Operation is "Login" or "SyncData")
                        stageCollection.WriteInfo(loginDesc, account);
                    if (decoded.Operation == "SyncData")
                        stageCollection.WriteTokens(loginDesc, account);
                    if (decoded.Operation == "RenewData")
                        giantBoss.WriteLobby(loginDesc, account, now);
                    if (decoded.Operation == "Login")
                    {
                        await alliance.WriteLoginAsync(session.Binding, loginDesc, cancellationToken);
                        teamBattleArena.WriteLogin(loginDesc, account, now);
                    }
                    if (decoded.Operation is "Login" or "GetAchievementList")
                        WorldBossRequests.WriteMissions(loginDesc, worldBossService.MissionStates(account));
                    if (loginDesc["stagePlayInfo"] is JsonObject playInfo)
                    {
                        shadowland.ProjectAccount(account, playInfo, now);
                        playInfo["cinematicRewardList"] = cinematicBattle.ProjectRewards(account, now);
                    }
                    else if (decoded.Operation == "RenewData")
                        shadowland.ProjectAccount(account, loginDesc, now);
                    if (decoded.Operation == "GetAchievementList")
                        await zombie.IncludeObjectivesAsync(session.Binding, loginDesc, cancellationToken);
                    if (decoded.Operation is "Login" or "GetAchievementList" or "RenewData")
                        dailyAchievements.WriteProgress(decoded.Operation, loginDesc, account, now);
                    if (decoded.Operation is "Login" or "GetAchievementList")
                        guidedTasks.WriteProgress(decoded.Operation, loginDesc, account);
                    timedActivities.WriteProgress(decoded.Operation, loginDesc, account, now);
                    if (decoded.Operation == "Login2")
                        eventDice.WriteLogin(loginDesc, account, now);
                    return Results.Bytes(codec.WriteResponse(login.ToJsonString(), session.PacketKey,
                        decoded.Operation is "Login" or "Login2"),
                        "application/octet-stream");
                case "ChangeNMSCommonLog" when session is not null:
                    return Results.Bytes(codec.WriteResponse(responses.Copy(decoded.Operation, now).ToJsonString(),
                        session.PacketKey, false), "application/octet-stream");
                case "CheckAccount":
                    return Results.Bytes(codec.WriteResponse(responses.CheckAccount(now).ToJsonString(), null, false),
                        "application/octet-stream");
                case "IamAlive" when session is not null:
                    return Results.Bytes(codec.WriteResponse(responses.IamAlive(now).ToJsonString(), session.PacketKey, false),
                        "application/octet-stream");
                default:
                    break;
            }
            // A null result does not identify which check failed. Do not guess
            // a data/eligibility reason, and do not change the client envelope.
            logger.LogWarning("Game fallback {Reason} for {Operation}, account {AccountId}",
                knownHandler ? session is null ? "missing-session" : "handler-no-result" : "no-matching-handler",
                operation, accountId);
            var unsupported = new JsonObject
            {
                ["err"] = 1, ["now"] = now, ["desc"] = "unsupported local operation"
            };
            return Results.Bytes(codec.WriteResponse(unsupported.ToJsonString(), session?.PacketKey, false),
                "application/octet-stream");
        }
        catch (Exception error) when (error is InvalidDataException or CryptographicException
            or DecoderFallbackException or FormatException)
        {
            // Existing 400 behavior, but distinguish decoding rejection from
            // failures after dispatch without logging packets/keys/values.
            logger.LogWarning("Game request failed at {Phase}, operation {Operation}, account {AccountId}, error type {ErrorType}",
                operation is null ? "packet-decoding" : "after-decoding", operation, accountId, error.GetType().Name);
            return Results.StatusCode(400);
        }
    }

    private static async Task<byte[]> ReadBinaryPartAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("请求应为 multipart/form-data。");
        }
        var boundary = HeaderUtilities.RemoveQuotes(contentType.Boundary).Value;
        if (string.IsNullOrEmpty(boundary)) throw new InvalidDataException("请求缺少 multipart boundary。");
        var reader = new MultipartReader(boundary, request.Body);
        while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
        {
            if (ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                && HeaderUtilities.RemoveQuotes(disposition.Name).Value == "bin")
            {
                using var buffer = new MemoryStream();
                await section.Body.CopyToAsync(buffer, cancellationToken);
                return buffer.ToArray();
            }
        }
        throw new InvalidDataException("请求缺少 bin 部分。");
    }
}
