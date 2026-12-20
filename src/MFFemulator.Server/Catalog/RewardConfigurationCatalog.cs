using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Shadowland;
using MFFemulator.Game.Story;
using MFFemulator.Game.WorldBoss;
using MFFemulator.Infrastructure.Content;

namespace MFFemulator.Server.Catalog;

public static class RewardConfigurationCatalog
{
    public static void ApplyPackages(this RewardConfiguration configuration, Dictionary<int, ShopReward[]> draws,
        ItemPackageContent packages, IReadOnlySet<int> equalPools, out IReadOnlyDictionary<int, ShopReward[]> heroDraws)
    {
        foreach (var id in draws.Keys.ToArray())
            draws[id] = equalPools.Contains(id)
                ? configuration.ApplyEqualDraw("item", "物品、补给及礼包随机奖励", id, draws[id])
                : configuration.ApplyDraw("item", "物品、补给及礼包随机奖励", id, draws[id]);
        heroDraws = configuration.ApplyDraws("hero-mail", "邮箱随机英雄", packages.HeroMailDraws);
    }

    public static MailboxContent Apply(this RewardConfiguration configuration, MailboxContent content,
        ItemPackageContent packages, EmblemContent emblems)
    {
        foreach (var id in content.LocalRandom.Keys.ToArray())
        {
            if (packages.HeroMailDraws.ContainsKey(id) ||
                emblems.Pools.TryGetValue(id, out var emblem) && emblem.Type == 300 && emblem.Source == "official")
                continue;
            content.LocalRandom[id] = configuration.Apply("mail", "邮箱补给及玩法奖励", id, content.LocalRandom[id],
                row => new(row.Reward.Type, row.Reward.Value, row.Reward.Quantity, row.Reward.Quantity,
                    row.Weight, row.Reward.Highlight, row.Reward.Jackpot),
                (row, weight) => row with { Weight = weight });
        }
        return content;
    }

    public static EmblemContent Apply(this RewardConfiguration configuration, EmblemContent content)
    {
        var pools = content.Pools.ToDictionary(entry => entry.Key, entry => entry.Value);
        foreach (var (id, pool) in content.Pools.Where(entry => entry.Value.Type == 300))
            pools[id] = pool with
            {
                Candidates = configuration.Apply("emblem", "徽章收藏奖励", id, pool.Candidates,
                    row => new(100, row.ItemId, row.Qty, row.Qty, row.Weight, row.Highlight, row.Jackpot),
                    (row, weight) => row with { Weight = weight }),
            };
        return content with
        {
            Pools = pools,
            Support = content.Support.ToDictionary(entry => entry.Key, entry =>
                configuration.Apply("emblem-support", "徽章支援奖励", entry.Key, entry.Value,
                    row => new(row.RewardType, row.RewardValue, row.RewardQty, row.RewardQty, row.Prob),
                    (row, weight) => row with { Prob = weight }, scale: 10_000,
                    mechanics: "重启后尚未领取的当日奖励预览会按新权重重新计算。")),
        };
    }

    public static StoryContent Apply(this RewardConfiguration configuration, StoryContent content) => content with
    {
        Stages = content.Stages.Select(stage =>
        {
            var clear = stage.ClearRewards.ToArray();
            var first = stage.FirstRewards.ToArray();
            var firstIndices = first.Index().Where(pair => pair.Item.Probability < RewardConfiguration.Million).ToArray();
            if (firstIndices.Length > 0)
            {
                var affected = configuration.Apply("story-first", "剧情首通随机掉落", stage.StageId, firstIndices,
                    entry => StoryRow(entry.Item), (entry, weight) => (entry.Index, entry.Item with { Probability = weight }),
                    independent: true);
                foreach (var (index, reward) in affected) first[index] = reward;
            }
            return stage with
            {
                FirstRewards = first,
                ClearRewards = clear.Length == 0 ? clear : configuration.Apply("story-clear", "剧情通关独立掉落",
                    stage.StageId, clear, StoryRow, (row, weight) => row with { Probability = weight }, independent: true),
            };
        }).ToArray(),
    };

    public static CraftingContent Apply(this RewardConfiguration configuration, CraftingContent content) => content with
    {
        Pools = content.Pools.ToDictionary(entry => entry.Key, entry =>
            (IReadOnlyList<CraftingCandidate>)configuration.Apply("craft", "制作及共享补给奖励", entry.Key,
                entry.Value.ToArray(), row => new(100, row.ItemId, row.Quantity, row.Quantity, row.Weight),
                (row, weight) => row with { Weight = weight })),
        Recipes = content.Recipes.ToDictionary(entry => entry.Key, entry =>
        {
            var recipe = entry.Value;
            var success = configuration.ApplyChance("craft-success", "制作成功率", entry.Key,
                "基础成功率，按大奖判定后剩余区间计算", recipe.SuccProb, 10_000);
            var jackpot = recipe.JackpotProb == 0 ? 0 : configuration.ApplyChance("craft-jackpot", "制作大奖率",
                entry.Key, "基础大奖率，制作机加成按原规则叠加", recipe.JackpotProb, 10_000);
            return recipe with { SuccProb = success, JackpotProb = jackpot };
        }),
    };

    public static WarContent Apply(this RewardConfiguration configuration, WarContent content, StoryContent story) => content with
    {
        DimensionHiddenDraws = configuration.ApplyDraws("dimension-hidden", "次元任务隐藏券奖励", content.DimensionHiddenDraws),
        HiddenStory = content.HiddenStory with
        {
            Draws = configuration.ApplyDraws("rift", "次元裂缝补给奖励", content.HiddenStory.Draws),
            ClearDrops = content.HiddenStory.ClearDrops.SelectMany(pool =>
                (pool.Key.Kind == 3 && pool.Count() > 1
                    ? configuration.Apply("rift-drop", "次元裂缝通关掉落", checked(pool.Key.Group * 100 + pool.Key.Step),
                        pool.ToArray(), row => new(row.Type, row.Item, row.Minimum, row.Maximum, row.Weight),
                        (row, weight) => row with { Weight = weight }, pool.Count() * WeightedRewardChoice.UniformWeight,
                        minimumWeight: 1, mechanics: "仅对该结算位置可实际发放的项目按权重抽取。")
                    : pool.AsEnumerable()).Select(row => (pool.Key, Row: row))).ToLookup(entry => entry.Key, entry => entry.Row),
        },
        StoryPieceConversion = content.StoryPieceConversion.SelectMany(pool =>
            configuration.Apply("story-convert", "剧情拼图随机转化", pool.Key, pool.ToArray(),
                row => new(100, row.Item, 1, 1, row.Weight), (row, weight) => row with { Weight = weight })
                .Select(row => (pool.Key, Row: row))).ToLookup(entry => entry.Key, entry => entry.Row),
        DimensionHeroPicks = content.DimensionHeroPicks.SelectMany(pool =>
            configuration.Apply("dimension-hero-refresh", "次元任务刷新目标英雄", pool.Key, pool.ToArray(),
                row => new(row.Type, row.Value, 1, 1, row.Weight), (row, weight) => row with { Weight = weight }))
            .ToLookup(row => row.Group),
        EpicResearch = content.EpicResearch.SelectMany(pool => pool.Select(research => research.Kind == 1
            ? research with
            {
                SecondItem = configuration.ApplyChance("epic-search", "主题任务搜集", research.Id,
                    "符合关卡类型时获得一份搜集进度", research.SecondItem, 10_000),
            }
            : research)).ToLookup(row => row.Id),
        StoreGoods = content.StoreGoods.SelectMany(pool =>
            configuration.Apply(pool.Key.Special ? "dispatch-store-special" : "dispatch-store", "派遣商店轮换",
                pool.Key.Group, pool.ToArray(), row => new(100, row.Item, row.Quantity, row.Quantity, row.Weight,
                    Label: $"商品 {row.Id}"), (row, weight) => row with { Weight = weight }, minimumWeight: 1,
                mechanics: "仅在当前可发放且尚未抽到的商品中按权重选取。"))
            .ToLookup(row => (row.Group, row.Special)),
        StoreGaugeChances = configuration.Apply("dispatch-gauge", "派遣商店进度暴击", 1, content.StoreGaugeChances,
            row => new(0, 0, 0, 0, row.Weight, Label: $"增加 {row.Units}/18 进度"),
            (row, weight) => (row.Units, weight), scale: 100),
        DispatchCategoryWeights = configuration.Apply("dispatch-offline-category", "派遣挂机奖励类别", 1,
            content.DispatchCategoryWeights, row => new(0, 0, 0, 0, row.Weight,
                Label: row.Category switch { 0 => "派遣商店刷新券", 1 => "体力和名单指定材料", _ => "其他材料" }),
            (row, weight) => (row.Category, weight), scale: 100, minimumWeight: 1,
            mechanics: "仅在实际符合派遣时间、VIP 和发放条件的类别之间按权重抽取。"),
        DispatchQuantityWeights = configuration.Apply("dispatch-offline-quantity", "派遣挂机奖励数量", 1,
            content.DispatchQuantityWeights, row => new(0, 0, 0, 0, row.Weight, Label: $"数量档 {row.Index + 1}"),
            (row, weight) => (row.Index, weight), scale: 100,
            mechanics: "同件奖励缺少高档时，按当前规则取其最高存在档。"),
        DimensionTargetDropPercent = configuration.ApplyChance("dimension-hero-drop", "次元任务掉落", 1,
            "目标英雄碎片掉落", content.DimensionTargetDropPercent, 100),
        DimensionExtraDropPercent = configuration.ApplyChance("dimension-extra-drop", "次元任务掉落", 1,
            "普通材料额外掉落", content.DimensionExtraDropPercent, 100),
        EpicMaterialDropPercent = configuration.ApplyChance("epic-material-drop", "主题任务掉落", 1,
            "主题部件掉落", content.EpicMaterialDropPercent, 100),
        LegendEmblemDropPercent = configuration.ApplyChance("legend-emblem-drop", "多元宇宙传奇掉落", 1,
            "徽章掉落", content.LegendEmblemDropPercent, 100),
        StoryPieceChanceByBonus = configuration.Apply("story-piece-chance", "剧情拼图奖励判定", 1,
            content.StoryPieceRules.SelectMany(pool => pool).Select(rule => rule.Bonus).Distinct().Order()
                .Select(bonus => (Bonus: bonus, Weight: content.StoryPieceChance(bonus))).ToArray(),
            row => new(0, 0, 0, 0, row.Weight, Label: $"符合条件的加成英雄 {row.Bonus} 名"),
            (row, weight) => (row.Bonus, weight), scale: 100, independent: true,
            mechanics: "当当前关卡有拼图和材料两类可发放奖励时进行这次判定。")
            .ToDictionary(row => row.Bonus, row => row.Weight),
        StoryPieceMaterialWeights = StoryMaterials(configuration, content, story),
    };

    public static StageCollectionContent Apply(this RewardConfiguration configuration, StageCollectionContent content)
    {
        var available = content.StageDrops.SelectMany(group => group).Concat(content.TypeDrops.SelectMany(group => group))
            .Distinct().Select(id => content.Pieces[id]).GroupBy(piece => piece.CollectionGroupId);
        var pieces = content.Pieces.ToDictionary();
        foreach (var group in available.Where(group => group.Count() > 1))
            foreach (var piece in configuration.Apply("archive-piece", "神盾局存档掉落分布", group.Key, group.ToArray(),
                row => new(0, row.CollectionId, 1, 1, row.Weight, Label: "收藏编号"),
                (row, weight) => row with { Weight = weight }, group.Count() * WeightedRewardChoice.UniformWeight,
                minimumWeight: 1, mechanics: "只考虑当前关卡能掉落、且该账号尚未收满的候选。"))
                pieces[piece.CollectionId] = piece;
        return content with
        {
            Pieces = pieces,
            DropPercent = configuration.ApplyChance("archive-drop", "神盾局存档掉落", 1,
                "已接入关卡的存档掉落", content.DropPercent, 100),
        };
    }

    public static WorldBossContent Apply(this RewardConfiguration configuration, WorldBossContent content) => content with
    {
        RarePickWeights = content.RarePicks.Where(entry => entry.Value.Length > 1)
            .Select(entry => (entry.Key, Weights: UniformRewardWeights(configuration, "world-boss-rare-candidate",
                "世界首领稀有奖励分布", entry.Key, entry.Value)))
            .Where(entry => entry.Weights is not null).ToDictionary(entry => entry.Key, entry => entry.Weights!),
        BookPools = content.BookPools.ToDictionary(entry => entry.Key, entry =>
            configuration.Apply("world-boss-book", "世界首领记录分布", entry.Key, entry.Value,
                row => new(100, row.Item, 1, 1, row.Weight), (row, weight) => row with { Weight = weight },
                scale: entry.Value.Sum(row => row.Weight))),
        PotentialSearch = content.PotentialSearch.ToDictionary(entry => entry.Key, entry =>
        {
            var rule = entry.Value;
            if (rule.Outcomes.Length <= 1) return rule;
            return rule with
            {
                Outcomes = configuration.Apply("world-boss-potential", "世界首领探索潜力", checked(rule.Group * 10 + rule.Grade),
                    rule.Outcomes, row => new(0, 0, 0, 0, row.Weight, Label: $"探索 {row.Points} 点"),
                    (row, weight) => row with { Weight = weight }),
            };
        }),
        RareChance = configuration.ApplyChance("world-boss-rare", "世界首领掉落", 1,
            "稀有奖励额外判定", content.RareChance, 20),
        RecordChance = configuration.ApplyChance("world-boss-record", "世界首领掉落", 1,
            "泰坦的记录随机掉落", content.RecordChance, 10),
    };

    public static ShadowlandContent Apply(this RewardConfiguration configuration, ShadowlandContent content)
    {
        var stages = content.InfiniteStages.Keys.Order().ToArray();
        IReadOnlyDictionary<int, int>? stageWeights = null;
        if (stages.Length > 1)
        {
            var weights = configuration.Apply("shadowland-stage", "暗影堡垒无限关卡轮换", 1,
                stages.Select(id => (Id: id, Weight: WeightedRewardChoice.UniformWeight)).ToArray(),
                row => new(0, row.Id, 0, 0, row.Weight, Label: "关卡"),
                (row, weight) => (row.Id, weight), stages.Length * WeightedRewardChoice.UniformWeight,
                minimumWeight: 1, mechanics: "改选时仍排除当前关卡。");
            if (weights.Any(row => row.Weight != WeightedRewardChoice.UniformWeight))
                stageWeights = weights.ToDictionary(row => row.Id, row => row.Weight);
        }
        return content with
        {
            InfiniteStageWeights = stageWeights,
            QuestWeights = content.Quest is { Candidates.Length: > 1 } quest
                ? UniformRewardWeights(configuration, "shadowland-quest", "暗影堡垒主题任务掉落", quest.Pool, quest.Candidates)
                : null,
        };
    }

    private static int[]? UniformRewardWeights(RewardConfiguration configuration, string scope, string group,
        int id, WarReward[] candidates, int minimumWeight = 0, string? mechanics = null)
    {
        var weights = configuration.Apply(scope, group, id,
            candidates.Select(reward => (Reward: reward, Weight: WeightedRewardChoice.UniformWeight)).ToArray(),
            row => new(row.Reward.Type, row.Reward.Value, row.Reward.Quantity, row.Reward.Quantity, row.Weight),
            (row, weight) => (row.Reward, weight), candidates.Length * WeightedRewardChoice.UniformWeight,
            minimumWeight: minimumWeight, mechanics: mechanics);
        return weights.All(row => row.Weight == WeightedRewardChoice.UniformWeight)
            ? null : weights.Select(row => row.Weight).ToArray();
    }

    private static RewardProbabilityRow StoryRow(StoryReward row) =>
        new(row.Type, row.Value, row.MinQuantity, row.MaxQuantity, row.Probability);

    private static IReadOnlyDictionary<(int Theme, int Difficulty, int Pool), IReadOnlyDictionary<WarReward, int>>
        StoryMaterials(RewardConfiguration configuration, WarContent content, StoryContent story)
    {
        var result = new Dictionary<(int, int, int), IReadOnlyDictionary<WarReward, int>>();
        var inputs = story.Stages.SelectMany(stage => content.StoryPieceRules[stage.StageId].Select(rule =>
            (Theme: stage.ThemeId, Difficulty: stage.IsUltimate ? 2 : 1, Pool: rule.Pool))).Distinct();
        foreach (var (theme, difficulty, pool) in inputs)
        {
            var pieces = content.StoryPieceRecipes[(theme, difficulty)].Select(row => row.Item).ToHashSet();
            var candidates = content.Candidates[pool].Where(row => !pieces.Contains(row.Value)).ToArray();
            if (candidates.Length <= 1) continue;
            var weights = UniformRewardWeights(configuration, $"story-piece-material-{theme}-{difficulty}",
                "剧情拼图未出时的材料奖励", pool, candidates, minimumWeight: 1,
                mechanics: "未出拼图后，按当前关卡可发放的副奖励候选抽取。");
            if (weights is not null)
                result.Add((theme, difficulty, pool), candidates.Zip(weights).ToDictionary(pair => pair.First, pair => pair.Second));
        }
        return result;
    }
}
