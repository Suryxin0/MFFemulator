using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Inventory;

public enum EquipmentFamily { Iso8, Special, Card, Artifact, Uru, Sword, Jarvis }

public sealed record EquipmentChoice(int Group, int Ability, int Skill, int Minimum, int Maximum,
    int Element = 0, bool Counted = false);

public sealed record EquipmentDesign(ItemDefinition Item, EquipmentFamily Family, int MinimumLevel, int MaximumLevel,
    int Level, int? Primary, IReadOnlyList<int> PrimaryAbilities, int InnateSkill,
    IReadOnlyList<EquipmentChoice[]> Slots, int CraftedSlots = 0);

public sealed record EquipmentPick(int Choice, int? Value, int Color = 0);

public sealed class GameMasterEquipment(IGameMasterStore store, ItemIndexContent index, MailboxService mailbox,
    Iso8Content stones, SpecialEquipmentContent gear, ComicCardContent cards, ArtifactContent artifacts,
    UruContent uru, SwordContent swords, JarvisContent jarvis)
{
    private readonly Dictionary<int, ItemDefinition> items = index.Items.ToDictionary(item => item.ItemId);

    public IEnumerable<ItemDefinition> Items(EquipmentFamily family) =>
        items.Values.Where(item => Family(item.ItemId) == family);

    public EquipmentFamily? Family(int id)
    {
        if (!items.TryGetValue(id, out var item)) return null;
        if (Iso8Service.IsIso8(item.ItemType) && stones.Item(id) is not null) return EquipmentFamily.Iso8;
        if (gear.Items.ContainsKey(id)) return EquipmentFamily.Special;
        if (cards.Items.ContainsKey(id)) return EquipmentFamily.Card;
        if (artifacts.Items.ContainsKey(id)) return EquipmentFamily.Artifact;
        if (uru.Items.ContainsKey(id)) return EquipmentFamily.Uru;
        if (jarvis.Chips.ContainsKey(id)) return EquipmentFamily.Jarvis;
        return id == swords.BlankId || swords.Forms.ContainsValue(id) ? EquipmentFamily.Sword : null;
    }

    public EquipmentDesign? Design(int id, int? level, int? primary)
    {
        if (Family(id) is not { } family) return null;
        var item = items[id];
        switch (family)
        {
            case EquipmentFamily.Iso8:
                var maxLevel = (int)stones.Rules["enchant_max_level"]!;
                var stone = stones.Item(id)!;
                var stoneSlots = stone["option_groups"]!.AsArray().Select(groupNode =>
                {
                    var group = (int)groupNode!;
                    return stones.Options(group).Select(row => new EquipmentChoice(group, (int)row!["ability_id"]!, 0,
                        (int)row["minimum"]!, (int)row["maximum"]!)).ToArray();
                }).ToArray();
                return new(item, family, 0, maxLevel, Math.Clamp(level ?? 0, 0, maxLevel), null, [], 0, stoneSlots);
            case EquipmentFamily.Special:
                var equipment = gear.Items[id];
                var variable = equipment.Options.Where(slot => slot is { GroupId: > 0, Type: 1 });
                var fixedGroups = equipment.Options.Reverse().Where(slot => slot is { GroupId: > 0, Type: 0 });
                var gearSlots = variable.Concat(fixedGroups).Select(slot => gear.Options[slot.GroupId]
                    .Select(row => new EquipmentChoice(slot.GroupId, row.Ability, row.Skill, row.Min, row.Max,
                        Counted: slot.Type == 1)).ToArray()).ToArray();
                return new(item, family, 0, 0, 0, null, [], equipment.InnateSkill, gearSlots);
            case EquipmentFamily.Card:
                var card = cards.Items[id];
                var quality = Math.Clamp(level ?? cards.MaxQuality, 1, cards.MaxQuality);
                var craftCount = Math.Max(0, card.Grade - cards.MaxGrade);
                var groups = cards.Qualities[card.BaseId][quality - 1].Take(Math.Min(card.Grade, cards.MaxGrade))
                    .Concat(Enumerable.Range(1, craftCount).Select(slot => cards.Awaken[100 * slot + quality].Options));
                var cardSlots = groups.Select(group => cards.Options[group]
                    .Select(row => new EquipmentChoice(group, row[0], row[1], row[2], row[3])).ToArray()).ToArray();
                return new(item, family, 1, cards.MaxQuality, quality, null, [], 0, cardSlots, craftCount);
            case EquipmentFamily.Artifact:
                var artifact = artifacts.Items[id];
                var artifactLevel = Math.Clamp(level ?? 0, 0, artifacts.MaxLevel);
                var primaryIds = artifact.Primary.Keys.Order().ToArray();
                var selected = primary is { } ability && artifact.Primary.ContainsKey(ability) ? ability : primaryIds[0];
                var rule = artifact.Primary[selected];
                var baseValue = artifacts.GradeLevels[artifact.Grade][artifactLevel];
                var artifactSlots = new List<EquipmentChoice[]> { new[] { new EquipmentChoice(0, selected, 0, baseValue, baseValue) } };
                foreach (var group in new[] { rule.PublicGroup, rule.PrivateGroup }.Where(group => group != 0))
                    artifactSlots.Add(artifacts.OptionGroups[group]
                        .Select(row => new EquipmentChoice(group, row.Type, row.SkillId, row.Min, row.Max)).ToArray());
                return new(item, family, 0, artifacts.MaxLevel, artifactLevel, selected, primaryIds, 0, artifactSlots);
            case EquipmentFamily.Sword when id != swords.BlankId:
                var swordMinimum = id == swords.SwordId ? 0 : swords.MaxLevel;
                var swordLevel = Math.Clamp(level ?? swords.MaxLevel, swordMinimum, swords.MaxLevel);
                var swordSlots = Enumerable.Range(1, swordLevel).Select(slot => swords.OptionGroups
                    .OrderByDescending(pair => swords.Forms[pair.Key] == id).ThenBy(pair => pair.Key)
                    .SelectMany(pair => swords.Options[pair.Value[slot]].Select(row =>
                        new EquipmentChoice(pair.Value[slot], row.Type, row.SkillId, row.Min, row.Max, pair.Key)))
                    .ToArray()).ToArray();
                return new(item, family, swordMinimum, swords.MaxLevel, swordLevel, null, [], 0, swordSlots);
            case EquipmentFamily.Jarvis:
                var levels = jarvis.Changes[id];
                var chipLevel = levels.Any(row => row.UpgradeValue == level) ? level!.Value : levels.Min(row => row.UpgradeValue);
                var chipSlots = levels.Single(row => row.UpgradeValue == chipLevel).ActiveGroups.Select(group =>
                    jarvis.Options[group].Select(row => new EquipmentChoice(group, row.Type, row.SkillId, 0, 0)).ToArray())
                    .ToArray();
                return new(item, family, levels.Min(row => row.UpgradeValue), levels.Max(row => row.UpgradeValue),
                    chipLevel, null, [], 0, chipSlots);
            default:
                return new(item, family, 0, 0, 0, null, [], 0, []);
        }
    }

    public Task<long> SendAsync(long accountId, int generation, int itemId, int level, int? primary,
        int quantity, IReadOnlyList<EquipmentPick> picks, CancellationToken token)
    {
        var design = Design(itemId, level, primary) ?? throw new ArgumentException("请选择装备。");
        if (design.Level != level || design.Primary != primary || design.Slots.Count != picks.Count)
            throw new ArgumentException("装备配置已变化，请重新选择词条。");
        var snapshot = design.Item.MaxStack == 1 || design.Family == EquipmentFamily.Jarvis;
        if (quantity <= 0 || snapshot && quantity > GameMasterDelivery.MaximumSeparateCopies)
            throw new ArgumentException("请核对发放数量。");

        var selected = new EquipmentChoice[picks.Count];
        var options = new string[picks.Count];
        var baseCount = picks.Count - design.CraftedSlots;
        for (var i = 0; i < picks.Count; i++)
        {
            var pick = picks[i];
            var slot = design.Slots[i];
            if (pick.Choice < 0 || pick.Choice >= slot.Length ||
                (i >= baseCount ? pick.Color is < 1 or > 3 : pick.Color != 0))
                throw new ArgumentException($"请选择第 {i + 1} 槽的有效词条和颜色。");
            var choice = selected[i] = slot[pick.Choice];
            if (pick.Value is < 0 || (choice.Skill != 0 && pick.Value is not null))
                throw new ArgumentException($"请核对第 {i + 1} 槽的数值。");
            options[i] = Encode(design.Family, choice, pick.Value ?? choice.Minimum);
        }
        if (design.Family == EquipmentFamily.Sword && itemId != swords.BlankId && itemId != swords.SwordId &&
            !selected.Any(choice => swords.Forms[choice.Element] == itemId))
            throw new ArgumentException("所选刀剑需要至少一条与其觉醒属性对应的词条。");

        var details = new JsonObject
        {
            ["enLv"] = level, ["enPt"] = 0, ["opt"] = string.Join(',', options.Take(baseCount)),
            ["lockYN"] = 0, ["wear"] = 0,
        };
        if (design.CraftedSlots != 0)
        {
            details["awakenOptionData"] = string.Join(',', options.Skip(baseCount));
            details["awakenColor"] = string.Join(',', picks.Skip(baseCount).Select(pick => pick.Color));
        }
        if (design.Family == EquipmentFamily.Sword) details["seuCnt"] = 0;

        return store.ExecuteManagementAsync(accountId, "gm.equipment.mail", (account, now) =>
        {
            if (account.Generation != generation)
                throw new ArgumentException("目标账号代次已变化，请刷新管理页。");
            var reference = snapshot
                ? mailbox.QueueEquipment(account, now, itemId, quantity, details)
                : mailbox.QueueNormal(account, 1, now, int.MaxValue, new MailReward(100, itemId, quantity));
            return new GameMasterMutation<long>(reference, JsonSerializer.Serialize(new { itemId, quantity, reference, generation }));
        }, token);
    }

    private static string Encode(EquipmentFamily family, EquipmentChoice choice, int value)
    {
        if (family == EquipmentFamily.Card && choice.Skill != 0)
            return FormattableString.Invariant($"{choice.Group}-0-0");
        var packed = FormattableString.Invariant($"{choice.Group}-{choice.Ability}-{(choice.Skill == 0 ? value : choice.Skill)}");
        return family == EquipmentFamily.Sword ? FormattableString.Invariant($"{packed}-{choice.Element}")
            : choice.Counted ? packed + "-1" : packed;
    }
}
