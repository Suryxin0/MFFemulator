using System.Globalization;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.CinematicBattle;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Rift;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Server.Protocol;

namespace MFFemulator.Server.Catalog;

// Derived from the loaded definitions. No player state, session, or gameplay write is needed.
public sealed record ItemUsage(GrantRoute Grant, string Status, string[] Sources, string[] Uses,
    string? Automated, string? Device, string? Earned, string? Used);

public sealed class ItemAudit
{
    public required IReadOnlyDictionary<int, ItemUsage> Rows { get; init; }
    public required string[] Issues { get; init; }

    public static ItemAudit Build(IServiceProvider services)
    {
        T Get<T>() where T : notnull => services.GetRequiredService<T>();
        var index = Get<ItemIndexContent>();
        var definitions = index.Items.ToDictionary(i => i.ItemId);
        var delivery = Get<GameMasterDelivery>();
        var rewards = Get<RewardInventory>();
        var opening = Get<ItemPackageService>();
        var packages = Get<ItemPackageContent>();
        var war = Get<WarContent>();
        var mailbox = Get<MailboxContent>();
        var emblems = Get<EmblemContent>();
        var jarvis = Get<JarvisContent>();
        var sources = new Dictionary<int, SortedSet<string>>();
        var uses = new Dictionary<int, SortedSet<string>>();
        var issues = new SortedSet<string>(StringComparer.Ordinal);
        var typeCounts = index.Items.CountBy(i => i.ItemType).ToDictionary();
        foreach (var type in index.TypeRows)
            if (typeCounts.GetValueOrDefault(type.ItemType) != type.ItemCount)
                issues.Add($"item-index.type_rows[{type.ItemType}] · 定义数不匹配");
        foreach (var entry in Get<AccountTemplate>().Items)
            if (!definitions.TryGetValue(entry.ItemId, out var def) || entry.ItemType != def.ItemType)
                issues.Add($"starter-template.items · 目录或类型不符 {entry.ItemId}");
        void Link(Dictionary<int, SortedSet<string>> map, int id, string path)
        {
            if (id == 0) return;
            if (!definitions.ContainsKey(id)) { issues.Add($"{path} · 缺物品 {id}"); return; }
            if (!map.TryGetValue(id, out var links)) map.Add(id, links = new(StringComparer.Ordinal));
            links.Add(path);
        }
        void Use(int id, string path) => Link(uses, id, path);
        void Source(int id, string path) => Link(sources, id, path);
        void Material(IEnumerable<int> ids, string path)
        {
            foreach (var id in ids.Distinct()) Use(id, path);
        }
        void Reward(int type, int value, string path)
        {
            if (type == 100)
            {
                Source(value, path);
                if (war.SpecialIcons.Contains(value) && path == "主题奖励") { Use(value, "账号图标权益"); return; }
                if (definitions.TryGetValue(value, out var d) && !rewards.CanAdd(value) &&
                    !emblems.Emblems.ContainsKey(value) && !jarvis.Chips.ContainsKey(value) && d.ItemType != 600)
                    issues.Add($"{path} · 核对专域发放 {value} (type {d.ItemType})");
            }
            if (type is not (300 or 307)) return;
            var pool = $"{path} · {(type == 300 ? "随机" : "自选")}池 {value}";
            if (definitions.TryGetValue(value, out var box) && box.ItemType == type)
                Source(value, path + "（池编号）");
            if (type == 300 && packages.Draws.TryGetValue(value, out var draws))
            {
                foreach (var row in draws.Where(r => r.Type == 100)) Source(row.Value, pool);
            }
            else if (type == 307 && mailbox.Selectors.TryGetValue(value, out var choices))
            {
                foreach (var row in choices.Where(r => r.Type == 100)) Source(row.Value, pool);
            }
            else if (emblems.Pools.TryGetValue(value, out var badge) && badge.Type == type)
                foreach (var row in badge.Candidates) Source(row.ItemId, pool);
            else if (type == 300 && mailbox.LocalRandom.TryGetValue(value, out var local))
            {
                foreach (var row in local.Where(r => r.Reward.Type == 100)) Source(row.Reward.Value, pool);
            }
            else if (!(type == 307 && (packages.ShopHeroChoices.ContainsKey(value) || Get<CraftingContent>().HeroChoices.ContainsKey(value))) &&
                     !(type == 300 && packages.HeroMailDraws.ContainsKey(value)))
                issues.Add($"{pool} · 待核专用池");
        }
        void Awards(IEnumerable<WarReward> rows, string path)
        {
            foreach (var reward in rows.Distinct()) Reward(reward.Type, reward.Value, path);
        }
        foreach (var stage in Get<StoryContent>().Stages)
            foreach (var row in stage.ClearRewards.Concat(stage.FirstRewards))
                Reward(row.Type, row.Value, row.Type is 300 or 307 ? "剧情 → 邮箱" : "剧情结算");
        foreach (var p in war.StoryBoxDraws.Keys) Reward(300, p, "剧情合成 → 即时兑现");
        Material(war.StoryPieceRecipes.SelectMany(g => g).Select(x => x.Item), "剧情合成");
        foreach (var pool in war.StoryPieceRules.SelectMany(g => g).Select(r => r.Pool).Distinct())
            Awards(war.Candidates[pool].Where(x => rewards.CanGrantFixed(x.Type, x.Value)), "剧情碎片");
        Awards(war.HiddenStory.FirstRewards.SelectMany(g => g), "隐藏剧情首通");
        foreach (var drop in war.HiddenStory.ClearDrops.SelectMany(g => g).Distinct())
            if (drop.Type == 100 && rewards.CanAdd(drop.Item)) Source(drop.Item, "隐藏剧情候选");
        foreach (var level in war.DispatchLevels.Values) Reward(level.Reward.Type, level.Reward.Value, "派遣升级 → 邮箱");
        foreach (var drop in war.DispatchTimedRewards.SelectMany(g => g).Distinct())
        {
            if (drop.Pool != 0) Awards(war.Candidates[drop.Pool], "派遣挂机候选");
            else Reward(drop.Reward.Type, drop.Reward.Value, "派遣挂机");
        }
        foreach (var row in war.StoreGoods.SelectMany(g => g))
        {
            Source(row.Item, "派遣商店");
            if (row.PriceType == 100) Use(row.PriceItem, "派遣商店支付");
        }
        Use(war.DimensionHiddenTicket, "次元隐藏奖励");
        foreach (var draw in war.DimensionHiddenDraws.Values.SelectMany(g => g))
            Reward(draw.Type, draw.Value, "次元隐藏奖励");
        Awards(war.DimensionMissions.Values.Select(m => m.Reward), "次元贡献");
        Awards(war.FirstClearRewards.SelectMany(g => g), "关卡首通");
        foreach (var stage in war.StageDrops)
        {
            var dimension = war.DimensionStages.ContainsKey(stage.Key);
            if (!dimension && war.Stages.GetValueOrDefault(stage.Key)?.IsEpicQuest != true) continue;
            foreach (var (_, id) in stage.Where(r => r.Kind == 3 && r.Item != 365 && rewards.CanAdd(r.Item)))
                Source(id, dimension ? "次元掉落候选" : "主题关卡候选");
        }
        Awards(war.EpicQuests.Values.SelectMany(x => x.Rewards.Concat(x.DeluxeRewards)), "主题奖励");
        Awards(war.EpicCollectionRewards.Values, "主题收藏");
        Material(war.EpicResearch.SelectMany(g => g).Where(x => x.ItemType == 100).Select(x => x.Item), "主题研究");
        Awards(war.EpisodeRewards.Concat(war.EpisodeExtraRewards).SelectMany(g => g), "传奇篇章");
        foreach (var row in war.EpisodeExtraRewards.SelectMany(g => g).Where(r => r.Type == 300))
            if (definitions.GetValueOrDefault(row.Value)?.ItemType == 300)
                Use(row.Value, "传奇额外奖励直接抽取");
        var craft = Get<CraftingContent>();
        foreach (var recipe in craft.Recipes.Values)
        {
            Material(recipe.Materials.Values.SelectMany(x => x).SelectMany(x => x.ItemIds), "制作材料");
            foreach (var (type, id) in new[] { (recipe.RewardType, recipe.RewardValue), (recipe.JackpotRewardType, recipe.JackpotRewardValue) })
            {
                if (type != 300) { if (id != 1) Reward(type, id, "制作"); continue; }
                if (!craft.Pools.TryGetValue(id, out var pool)) issues.Add($"制作 {recipe.ExchangeId} · 缺池 {id}");
                else foreach (var r in pool) Reward(100, r.ItemId, $"制作池 {id}");
            }
        }
        var cinematicOffers = Get<CinematicBattleContent>().DeluxeOffers.Values.ToDictionary(offer => offer.GoodsId);
        foreach (var offer in Get<ShopCatalog>().Offers.Values)
        {
            if (offer.PriceType == 100) Use(offer.PriceItem, "商城支付");
            if (cinematicOffers.TryGetValue(offer.Id, out var deluxe))
            {
                if (deluxe.Primary.Type == 100)
                {
                    Source(deluxe.Primary.Value, "传奇战斗商城礼包定义");
                    Use(deluxe.Primary.Value, "传奇战斗礼包领取");
                }
                foreach (var reward in deluxe.Contents) Reward(reward.Type, reward.Value, "传奇战斗极限礼包");
            }
            else if (offer.NativeHero is { } recruitment)
            {
                Use(offer.Reward.Value, "英雄商店直招包装");
                Reward(recruitment.DuplicateReward.Type, recruitment.DuplicateReward.Value, "英雄商店重复招募");
            }
            else if (offer.Package is { } package)
            {
                Source(offer.Reward.Value, "商城组合包发货");
                foreach (var attachment in package)
                    Reward(attachment.Type, attachment.Value, "商城 → 商品邮件");
            }
            else if (offer.Candidates is { } candidates)
            {
                foreach (var candidate in candidates) Reward(candidate.Type, candidate.Value, $"商城候选 {offer.Reward.Value}");
            }
            else if (offer.Reward.Type == 100 && definitions.TryGetValue(offer.Reward.Value, out var container) &&
                ItemPackageContent.IsContainer(container.ItemType) &&
                packages.Packages.GetValueOrDefault(container.UseValue) is { Length: > 0 } contents)
            {
                // The shop grants the usable container. Its attachments are awarded when opened.
                Source(container.ItemId, "商城道具包");
                Use(container.ItemId, "背包打开组合包");
                foreach (var attachment in contents)
                    Reward(attachment.Type, attachment.Value, "商城道具包 → 背包打开");
            }
            else Reward(offer.Reward.Type, offer.Reward.Value, "商城");
        }
        foreach (var offer in Get<ShopRedemptionContent>().Offers.Values)
        {
            foreach (var r in offer.Rewards.Concat(offer.Bonuses.Select(x => x.Reward)))
                Reward(r.Type, r.Value, offer.Offer.Reward.Type == 103 ? "积分商城 → 商品邮件" : "积分商城");
            if (offer.Subscription is { } term)
            {
                foreach (var reward in term.Choices)
                    Reward(reward.Type, reward.Value, "期限权益 → 每日自选");
                Reward(term.RenewalReward.Type, term.RenewalReward.Value, "期限权益续订奖励");
            }
        }
        var growth = Get<HeroGrowthContent>();
        Material(growth.Summons.Values.Select(r => r.MaterialId), "英雄招募");
        Material(growth.Ranks.Values.Select(r => r.MapId), "英雄升星");
        Material(growth.Masteries.Values.Select(r => r.MaterialId), "精通");
        Material(growth.Chips.Keys, "英雄升级");
        Material(Get<HeroTypeContent>().Tickets.Keys, "类型券");
        Material(Get<EquipmentContent>().Transitions.Values.SelectMany(x => x.Materials).Select(x => x.Id), "装备强化");
        var addon = Get<HeroAddonContent>();
        Material(addon.Groups.Values.SelectMany(x => x.Price.Materials).Select(x => x.Id), "精英装备解锁");
        Material(addon.Levels.Values.Where(x => x.Outcomes.Length == 0)
            .SelectMany(x => x.Price.Materials).Select(x => x.Id), "精英装备升级");
        Material(addon.Levels.Values.Where(x => x.Outcomes.Length > 0)
            .SelectMany(x => x.Price.Materials).Select(x => x.Id), "精英装备突破");
        var higher = Get<HigherGrowthContent>();
        Material(higher.Tiers.Values.SelectMany(x => x.Materials).Select(x => x.Id), "英雄升阶");
        Material(higher.Potentials.Values.SelectMany(x => x.Materials).Select(x => x.Id), "潜力");
        Material(higher.LevelMaterials.Keys.Select(key =>
            int.Parse(key.AsSpan(key.LastIndexOf(':') + 1), CultureInfo.InvariantCulture)), "英雄潜力开放后升级");
        var uniforms = Get<UniformContent>();
        Material(uniforms.Upgrades.Values.SelectMany(x => x.Materials).Select(x => x.Id), "制服升品");
        Material(uniforms.Consumables.Keys, "制服票券");
        var special = Get<SpecialEquipmentContent>();
        Material(special.Items.Keys, "特殊装备");
        Material(special.Materials.Keys, "特殊装备强化材料");
        Material(special.Tickets.Keys, "特殊装备换券");
        Material(Get<ComicCardContent>().Items.Keys, "漫画卡");
        Material(Get<ComicCardContent>().ReawakenTickets.Keys, "漫画卡精工");
        Material(Get<ArtifactContent>().Items.Keys, "神器");
        var uru = Get<UruContent>();
        Material(uru.Items.Keys, "乌鲁与奥丁");
        Material(uru.Tickets, "乌鲁增幅");
        Material(uru.Awaken.Values.Select(row => row.Dust), "乌鲁觉醒材料");
        Material(emblems.Emblems.Keys, "徽章");
        var agent = Get<AgentContent>().EnchantMaterials.Select(x => (x.ItemType, x.ItemGrade)).ToHashSet();
        Material(Get<HeroTypeContent>().Rules.Values.Select(x => x.MaterialId), "类型强化");
        foreach (var recipe in Get<HeroTypeContent>().MaterialRecipes)
        {
            var label = recipe.Mode == 1 ? "类型强化材料转换" : "类型强化材料分解";
            Use(recipe.MaterialId, label);
            Source(recipe.ResultId, label);
        }
        Material(war.HiddenStory.OpeningPrices.Values.Where(x => x.Type == 100).Select(x => x.Value), "次元裂缝开房");
        var rankMaterials = Get<RiftStoneContent>();
        foreach (var rule in rankMaterials.Recipes.Values)
        {
            var label = rankMaterials.MaterialTypes[rule.Item] == RiftStoneService.ItemType ? "次元裂缝召唤石" : "英雄升阶材料";
            Use(rule.Material, label + "合成");
            Source(rule.Item, label + "合成");
            Use(rule.Item, label + "分解");
            Source(rule.DisassemblyItem, label + "分解");
        }
        Material(emblems.Emblems.Values.Select(x => x.MapId), "徽章升级");
        Material(emblems.Emblems.Values.Select(x => x.MapId), "碎片制作徽章");
        Use(9821, "徽章升级");
        Use(Get<AgentContent>().TokenItemId, "特工强化");
        Use(Get<ArtifactContent>().DustItemId, "神器强化");
        Use(Get<ComicCardContent>().CoreItem, "漫画卡精工");
        Use(Get<SpecialEquipmentContent>().CoreItem, "特殊装备精炼");
        var swords = Get<SwordContent>();
        Use(swords.BlankId, "刀剑附魔");
        Material(swords.Forms.Values, "刀剑装卸和培养");
        Use(swords.UndoItemId, "刀剑还原附魔");
        Material(swords.RuneWeights.Keys, "刀剑附魔符石");
        var squads = Get<SquadContent>();
        Use(squads.CommonToken, "协作收藏属性提升");
        foreach (var group in squads.Groups)
        {
            Use(group.Value.Token, $"协作收藏 {group.Key} 属性提升");
            Source(group.Value.Token, $"协作收藏 {group.Key} 成就与属性成长");
        }
        Material(jarvis.Chips.Keys, "J.A.R.V.I.S. 芯片装配");
        Material(jarvis.Upgrades.Values.SelectMany(x => x).SelectMany(x => x.MaterialIds), "J.A.R.V.I.S. 升级");
        Material(jarvis.Reroll.Values.SelectMany(x => x.MaterialIds), "J.A.R.V.I.S. 词条");
        var collections = Get<StageCollectionContent>();
        Material(collections.Recipes.SelectMany(rows => rows).Select(row => row.Material), "神盾局存档转换");
        foreach (var group in collections.Tokens)
            Material(group.Select(x => x.ItemId), $"活动标志存档 {group.Key}");
        foreach (var award in collections.TokenRewards.Values.Where(row => row.RewardType != 0))
            Reward(award.RewardType, award.RewardValue, $"活动标志存档 {award.GroupId}");
        foreach (var id in war.StoryBoxDraws.Keys) Use(id, "剧情合成池键");
        var rows = new SortedDictionary<int, ItemUsage>();
        foreach (var item in definitions.Values)
        {
            int id = item.ItemId, type = item.ItemType;
            var route = delivery.Route(item);
            if (agent.Contains((type, item.Grade))) Use(id, "特工强化");
            if (HeroGrowthService.IsGrowthTicket(type)) Use(id, type is 308 or 310 ? "英雄升星" : "英雄精通");
            if (type is 320 or 336 or 337) Use(id, "英雄类型强化券");
            if (HeroPromotionTicketService.Handles(type)) Use(id, "英雄晋升");
            if (PotentialTicketAction.ForItemType(type) is not null) Use(id, "潜力券");
            if (Iso8Service.IsIso8(type) || type == 340) Use(id, "ISO-8");
            if (type is Iso8Service.IndividualEnhancementMaterialType or 319) Use(id, "ISO-8 强化");
            if (type is 350 or 351) Use(id, "背包补充资源");
            if (type == 301) Use(id, "扫荡");
            if (type == PlayerProfileService.NicknameTicketType && PlayerProfileService.IsNicknameTicket(id)) Use(id, "账号改名");
            if (type == 800) Use(id, "省电主题");
            if (type == LobbyThemeService.ItemType) Use(id, "大厅主题激活与选用");
            if (type == SpecialIconService.ItemType && route is GrantRoute.Instance or GrantRoute.Mail)
                Use(id, "账号图标解锁与选用");
            if (type == 600 && id == 1) Use(id, "制作金币直接到账");
            if (type == 300 && emblems.Pools.TryGetValue(id, out var badge) && badge.Type == 300)
                Use(id, "徽章抽选池");
            if (route == GrantRoute.Supply) Use(id, "邮箱补给");
            if (route == GrantRoute.Selector) Use(id, "邮箱自选");
            if (route == GrantRoute.Package) Use(id, "邮箱商品组合包");
            if ((type == 307 || ItemPackageContent.IsContainer(type)) && opening.CanOpen(id))
                Use(id, type switch { 300 => "背包随机补给", 307 => "背包自选", _ => "背包开包" });
            if (type is >= 400 and <= 403 && packages.Packages.TryGetValue(item.UseValue, out var contents))
            {
                foreach (var part in contents)
                {
                    if (part.Type == 100 && !definitions.ContainsKey(part.Value))
                        issues.Add($"礼包 {id} · 缺子物品 {part.Value}");
                    if (route == GrantRoute.Instance && !rewards.CanResolve(part))
                        issues.Add($"礼包 {id} · 不支持子奖励 {part.Type}/{part.Value}");
                }
            }
            if (route == GrantRoute.Instance && packages.NonInventoryDraws.ContainsKey(id)) issues.Add($"错误容器 {id}");
            var input = sources.GetValueOrDefault(id)?.ToArray() ?? [];
            var output = uses.GetValueOrDefault(id)?.ToArray() ?? [];
            var status = type == 600 ? "余额或资源映射" : type == 601 && output.Length == 0 ? "等待关联玩法" : (input.Length > 0, output.Length > 0) switch
            {
                (true, true) => "已关联产出与用途",
                (true, false) => "部分路径 · 核对用途",
                (false, true) => "部分路径 · 核对来源",
                _ when type is 300 or 307 or >= 400 and <= 403 => "规则待确认",
                _ when route != GrantRoute.None => "可持有 · 用途待核",
                _ => "仅目录 · 待核"
            };
            var automatic = id switch
            {
                5014 or 1056 => "NativeUseItemOpensPackagesAndWeightedEquipmentBoxesAtomically",
                503008201 or 503000101 => "LocalPoolBindsAtOpenWhileExistingGiftAndReceiptSurviveChanges",
                2001 => "DimensionSweepAndContributionAdvanceEpicQuestExactlyOnce",
                1000013 => "ChapterRewardsFundTheWholeGrowthModuleAndSurviveReopening",
                13100 => "RewardsKeepUnlimitedStacksWithoutOverwritingExistingItemsAndIncludeLowProbabilityDrops / StoryDrawsRecoverAsSuppliesThenGrantOneActualItemAcrossRestart",
                2501 or 2601 or 2704 or 2805 => "GrowthTicketsUpdateAllCurrentFormsAndKeepGroupAssignmentsAcrossRestart",
                13101 or 13515 or 1069 or 1777 => "StoryDrawsRecoverAsSuppliesThenGrantOneActualItemAcrossRestart",
                13010 => "DispatchStoreAndPassiveClaimKeepTheirStateAcrossRestart",
                14009 => "FairyQueenDeluxeThemeCanBeClaimedActivatedAndSelectedAcrossRestart",
                4010001 or 4020001 => "BothStoryBoxesUsePublishedPoolsAndReplayTheOriginalDraw",
                2248 => "ConverterHeroSelectorGrantsUpgradesAndConvertsDuplicates",
                2418 or 2423 => "SwordSelectorCreatesARealSwordAndKeepsItsReceiptAcrossRestart",
                5002 => "UniformPackageKeepsItsRewardMailsOnFailedBatchAndAltersOwnershipOnce",
                1015 => "HeroSupplyInInventoryRollsAndConsumesWithoutChangingItsSavedReceipt",
                8101 => "AdditionalTargetVersionIconCanBeGrantedConsumedSelectedAndReloaded",
                8001 or 8002 => "LocalNicknameUsesStarterAndPurchasedTicketsAcrossRestart",
                7001 => "IndividualIso8EnhancementMaterialsAreGrantedAndConsumedAsSeparateInstances",
                10199001 => "LegacyStackMergeBacksUpFirstAndCanRecoverFromAnInterruptedWrite",
                _ => null
            };
            var device = id switch
            {
                13010 or 14009 or 4010001 or 4020001 => "Phase37 MuMu",
                2248 => "Phase35 首次领取",
                _ => null
            };
            if (id is 4010001 or 4020001) status = "测试名称 · 实际用作剧情池键";
            if (type is 350 or 351) automatic = "RechargeStacksConsumeOnceAndPreserveOverflow";
            if (automatic is not null && input.Length > 0 && output.Length > 0 && device is not null &&
                id is not (4010001 or 4020001)) status = "已支持 · 已验证分支";
            // Conservative per-definition evidence, independent of catalogue links and administrator grants.
            var earned = id switch
            {
                1000013 => "普通剧情通关 → 英雄碎片",
                13100 => "普通剧情掉落 → 随机补给",
                13010 => "派遣升级 → 随机补给",
                14009 => "妖精皇后豪华奖励",
                2248 => "制作 → 英雄自选",
                _ => null
            };
            var used = id switch
            {
                1000013 => "碎片招募", 2001 => "扫荡", 14009 => "背景激活",
                2248 => "选择英雄", 5014 or 1056 => "背包开包",
                9911 or 9921 => "补充资源", 2501 or 2704 => "进阶", 2601 or 2805 => "精通",
                13010 or 13100 or 13101 or 13515 or 1069 or 1777 => "补给开领",
                _ => null
            };
            rows.Add(id, new(route, status, input, output, automatic, device, earned, used));
        }
        return new ItemAudit { Rows = rows, Issues = issues.ToArray() };
    }
}
