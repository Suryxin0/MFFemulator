using System.Globalization;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Content;

namespace MFFemulator.Server.Catalog;

internal static class EquipmentProbabilityCatalog
{
    private const int BasisPoints = 10_000;

    internal static HeroGrowthContent ApplyEquipment(this RewardConfiguration config, HeroGrowthContent content) =>
        content with
        {
            Options = content.Options.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<HeroOptionRule>)config.Apply(
                "equipment.option", "英雄装备词条", pair.Key, pair.Value.ToArray(),
                row => new(0, row.Type, row.Minimum, row.Maximum, row.Probability, Label: $"属性 {row.Type}"),
                (row, weight) => row with { Probability = weight }, BasisPoints)),
        };

    internal static EquipmentContent ApplyEquipment(this RewardConfiguration config, EquipmentContent content) =>
        content with
        {
            Options = content.Options.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<EquipmentOption>)config.Apply(
                "equipment.option", "英雄装备词条", pair.Key, pair.Value.ToArray(),
                row => new(0, row.Type, row.Minimum, row.Maximum, row.Weight, Label: $"属性 {row.Type}"),
                (row, weight) => row with { Weight = weight }, BasisPoints)),
            Points = content.Points.ToDictionary(pair => pair.Key, pair => pair.Value with
            {
                Outcomes = config.Apply(Scope("equipment.enhance", pair.Key), $"英雄装备强化进度 · {pair.Key}", Rank(pair.Key),
                    pair.Value.Outcomes.ToArray(), row => new(0, row.Points, 0, 0, row.Weight, Label: $"进度 {row.Points}"),
                    (row, weight) => row with { Weight = weight }),
            }),
        };

    internal static HeroTypeContent ApplyEquipment(this RewardConfiguration config, HeroTypeContent content) =>
        content with
        {
            Rules = content.Rules.ToDictionary(pair => pair.Key, pair => pair.Value with
            {
                Probability = config.ApplyChance(Scope("hero.type", pair.Key), $"英雄类型强化 · {pair.Key}",
                    Rank(pair.Key), "强化成功", pair.Value.Probability),
            }),
        };

    internal static HeroAddonContent ApplyEquipment(this RewardConfiguration config, HeroAddonContent content) =>
        content with
        {
            Levels = content.Levels.ToDictionary(pair => pair.Key, pair => pair.Value.Outcomes.Length == 0 ? pair.Value : pair.Value with
            {
                Outcomes = config.Apply("hero.addon.rank", "精英装备突破", pair.Key, pair.Value.Outcomes,
                    row => new(0, row.SuccessType, row.Points, row.Points, row.Weight, Label: $"突破结果 {row.SuccessType}"),
                    (row, weight) => row with { Weight = weight }, content.PointLimit),
            }),
        };

    internal static SpecialEquipmentContent ApplyEquipment(this RewardConfiguration config, SpecialEquipmentContent content) =>
        content with
        {
            Options = content.Options.ToDictionary(pair => pair.Key, pair => config.Apply(
                "special-equipment.option", "特殊装备词条", pair.Key, pair.Value,
                row => new(0, row.Skill != 0 ? row.Skill : row.Ability, row.Min, row.Max, row.Weight,
                    Label: row.Skill != 0 ? $"技能 {row.Skill}" : $"属性 {row.Ability}"),
                (row, weight) => row with { Weight = weight }, BasisPoints)),
            Awaken = content.Awaken.ToDictionary(pair => pair.Key, pair => pair.Value with
            {
                Chance = config.Apply("special-equipment.awaken", "C.T.P. 精炼", pair.Key, new[] { pair.Value.Chance },
                    weight => new(0, 0, 0, 0, weight, Label: "精炼成功"), (_, weight) => weight, BasisPoints,
                    independent: true, mechanics: "此处为随机成功率，原有确认次数保底仍生效。")[0],
            }),
        };

    internal static ArtifactContent ApplyEquipment(this RewardConfiguration config, ArtifactContent content) =>
        content with
        {
            OptionGroups = content.OptionGroups.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<ArtifactOption>)config.Apply(
                "artifact.option", "神器词条", pair.Key, pair.Value.ToArray(),
                row => new(0, row.SkillId, row.Min, row.Max, row.Weight, Label: $"技能 {row.SkillId} / 条目 {row.Id}"),
                (row, weight) => row with { Weight = weight }, ArtifactContent.OptionScale)),
            Transfer = content.Transfer.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<ArtifactTransfer>)config.Apply(
                "artifact.transfer", "神器强化等级转移", pair.Key, pair.Value.ToArray(),
                row => new(0, row.Level, row.Level, row.Level, row.Weight, Label: $"保留等级 {row.Level}"),
                (row, weight) => row with { Weight = weight }, ArtifactContent.ProbabilityScale)),
        };

    internal static ArtifactPrimaryWeights ApplyEquipment(this RewardConfiguration config, ArtifactPrimaryWeights content) =>
        content with
        {
            Primary = config.Apply("artifact.primary", "神器首条属性", 0, content.Primary.ToArray(),
                row => new(0, row.Key, 0, 0, row.Value, Label: $"首条属性 {row.Key}"),
                (row, weight) => new KeyValuePair<int, int>(row.Key, weight)).ToDictionary(),
        };

    internal static UruContent ApplyEquipment(this RewardConfiguration config, UruContent content) =>
        content with
        {
            Amp = config.Apply("uru.amplify", "乌鲁增幅位置组合", 0, content.Amp.ToArray(),
                row => new(0, 0, row.Slots.Count, row.Slots.Count, row.Weight,
                    Label: $"槽位 {string.Join('、', row.Slots.Select(slot => slot + 1))}"),
                (row, weight) => row with { Weight = weight }, UruContent.ProbabilityScale),
            Awaken = content.Awaken.ToDictionary(pair => pair.Key, pair => pair.Value with
            {
                Chance = config.ApplyChance(Scope("uru.awaken", pair.Key), $"乌鲁觉醒 · {pair.Key}", Rank(pair.Key),
                    "获得奥丁的祝福", pair.Value.Chance, UruContent.ProbabilityScale),
            }),
        };

    internal static UruComposeContent ApplyEquipment(this RewardConfiguration config, UruComposeContent content) =>
        content with
        {
            Same = content.Same.ToDictionary(pair => pair.Key, pair => WithUruOutcomes(config,
                "uru.compose.single", "乌鲁单次合成", pair.Key, pair.Value)),
            Batch = content.Batch.ToDictionary(pair => pair.Key, pair => WithUruOutcomes(config,
                "uru.compose.batch", "乌鲁批量合成", pair.Key, pair.Value)),
        };

    private static UruComposeWeights WithUruOutcomes(RewardConfiguration config, string scope, string group,
        int id, UruComposeWeights rule) => rule with
        {
            Outcomes = config.Apply(scope, group, id, rule.Outcomes.ToArray(),
                row => new(100, row.Id, 1, 1, row.Weight), (row, weight) => row with { Weight = weight }, UruContent.ProbabilityScale),
        };

    internal static UniformContent ApplyEquipment(this RewardConfiguration config, UniformContent content) =>
        content with
        {
            OptionPools = content.OptionPools.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<UniformOption>)config.Apply(
                "uniform.option", "制服词条", pair.Key, pair.Value.ToArray(),
                row => new(0, row.Ability, row.Min, row.Max, row.Weight, Label: $"属性 {row.Ability} / 条目 {row.Id}"),
                (row, weight) => row with { Weight = weight }, BasisPoints)),
        };

    internal static SwordContent ApplyEquipment(this RewardConfiguration config, SwordContent content) =>
        content with
        {
            RuneWeights = content.RuneWeights.ToDictionary(rune => rune.Key, rune => rune.Value.ToDictionary(
                level => level.Key, level => config.Apply($"sword.rune.{rune.Key}", $"刀剑附魔符石 {rune.Key}", level.Key,
                    level.Value.Index().ToArray(), row => new(0, row.Index + 1, 0, 0, row.Item, Label: $"元素 {row.Index + 1}"),
                    (row, weight) => (row.Index, weight)).Select(row => row.Item).ToArray())),
            Options = content.Options.ToDictionary(pair => pair.Key, pair => config.Apply("sword.option", "刀剑词条",
                pair.Key, pair.Value, row => new(0, row.SkillId == 0 ? row.Type : row.SkillId, row.Min, row.Max, row.Prob,
                    Label: row.SkillId == 0 ? $"属性 {row.Type}" : $"技能 {row.SkillId}"),
                (row, weight) => row with { Prob = weight }, BasisPoints)),
        };

    internal static JarvisContent ApplyEquipment(this RewardConfiguration config, JarvisContent content) =>
        content with
        {
            Options = content.Options.ToDictionary(pair => pair.Key, pair => config.Apply("jarvis.option", "J.A.R.V.I.S. 词条",
                pair.Key, pair.Value, row => new(0, row.SkillId, 0, 0, row.Prob, Label: $"技能 {row.SkillId}"),
                (row, weight) => row with { Prob = weight }, BasisPoints)),
        };

    internal static SquadContent ApplyEquipment(this RewardConfiguration config, SquadContent content) =>
        content with
        {
            Groups = content.Groups.ToDictionary(group => group.Key, group => group.Value with
            {
                Special = group.Value.Special.ToDictionary(level => level.Key, level => level.Value with
                {
                    SuccessProb = config.ApplyChance($"squad.special.{group.Key}", $"协作收藏特殊属性 · 组 {group.Key}",
                        level.Key, "升级成功", level.Value.SuccessProb, BasisPoints),
                }),
            }),
        };

    internal static Iso8Content ApplyEquipment(this RewardConfiguration config, Iso8Content content) =>
        content.ConfigureProbabilities(
            (id, rows) => config.Apply("iso8.option", "ISO-8 词条", id, rows,
                row => new(0, row.Ability, row.Minimum, row.Maximum, row.Weight, Label: $"属性 {row.Ability} / 条目 {row.Id}"),
                (row, weight) => row with { Weight = weight }, BasisPoints).Select(row => row.Weight).ToArray(),
            (id, rows) => config.Apply("iso8.set", "ISO-8 套装转换", id, rows,
                row => new(0, row.SetId, 0, 0, row.Weight, Label: $"套装 {row.SetId}"),
                (row, weight) => row with { Weight = weight }, rows.Sum(row => row.Weight)).Select(row => row.Weight).ToArray(),
            (grade, level, weight, scale) => config.ApplyChance($"iso8.critical.{grade}", $"ISO-8 强化暴击 · {grade} 星",
                level, "强化暴击", weight, scale));

    internal static ComicCardContent ApplyEquipment(this RewardConfiguration config, ComicCardContent content)
    {
        var used = content.Items.Values.GroupBy(card => card.BaseId)
            .SelectMany(cards => content.Qualities[cards.Key].SelectMany(quality =>
                quality.Take(Math.Min(content.MaxGrade, cards.Max(card => card.Grade)))))
            .Concat(content.Awaken.Values.Select(row => row.Options)).ToHashSet();
        var options = new Dictionary<int, int[][]>(content.Options);
        foreach (var id in used)
        {
            var candidates = options[id];
            if (candidates.Length == 1) continue;
            options[id] = config.Apply("comic-card.option", "漫画卡词条", id, candidates,
                row => new(0, row[1] == 0 ? row[0] : row[1], row[2], row[3], row[4],
                    Label: row[1] == 0 ? $"属性 {row[0]}" : $"技能 {row[1]}"),
                (row, weight) => [row[0], row[1], row[2], row[3], weight], BasisPoints);
        }
        return content with { Options = options };
    }

    internal static ComicCardProbabilities ApplyEquipment(this RewardConfiguration config, ComicCardProbabilities content) =>
        content.ConfigureProbabilities(
            (grade, rows) => config.Apply("comic-card.quality", "漫画卡合成品质", grade, rows,
                row => new(0, row.Value, 0, 0, row.Weight, Label: $"品质 {row.Value}"),
                (row, weight) => row with { Weight = weight }),
            (grade, rows) => config.Apply("comic-card.convert-quality", "漫画卡属性转换品质", grade, rows,
                row => new(0, row.Value, 0, 0, row.Weight, Label: $"品质 {row.Value}"),
                (row, weight) => row with { Weight = weight }),
            rows => config.Apply("comic-card.color", "漫画卡精工颜色", 0, rows,
                row => new(0, row.Value, 0, 0, row.Weight, Label: $"颜色 {row.Value}"),
                (row, weight) => row with { Weight = weight }, rows.Sum(row => row.Weight),
                mechanics: "保留公示合计 999999 的重抽尾差。"));

    private static string Scope(string category, string key) => $"{category}.{key[..key.LastIndexOf(':')].Replace(':', '.')}";

    private static int Rank(string key) => int.Parse(key.AsSpan(key.LastIndexOf(':') + 1), CultureInfo.InvariantCulture);
}
