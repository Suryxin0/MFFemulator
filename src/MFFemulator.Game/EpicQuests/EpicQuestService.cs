using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record EpicQuestChange(WarMissionRewards Rewards, JsonObject? Hero = null,
    long? Representative = null, JsonArray? Squad = null, IReadOnlyList<InventoryAmount>? Used = null,
    bool Mailed = false, WarReward? ClaimedHeroReward = null, JsonObject? Agent = null);

public sealed record EpicCollectionState(JsonArray Parts, JsonArray Claimed);
public sealed record EpicPartDrop(int Part, int Quantity);

public sealed class EpicQuestService(IHeroGrowthAccountStore accounts, WarContent content,
    WarMissionService awards, HeroGrowthContent growth, HigherGrowthContent higher,
    HeroClosureContent native, EquipmentContent equipment, SquadService squad, MailboxService mailbox,
    CraftingHeroRewards heroRewards)
{
    private const string State = "eqInfo";
    private const string CollectionParts = "eqcpList";
    private const string CollectionClaims = "eqcrList";
    private const int CompleteId = 9999999;
    private readonly IReadOnlyDictionary<int, EpicQuest> firstQuests = content.EpicQuests.Values
        .GroupBy(quest => quest.Group).ToDictionary(group => group.Key, group => group.MinBy(quest => quest.Id)!);
    private readonly IReadOnlyDictionary<int, IReadOnlyList<HeroOptionRule>> nativeEquipmentOptions =
        equipment.Options.ToDictionary(group => group.Key, group => (IReadOnlyList<HeroOptionRule>)group.Value
            .Select(option => new HeroOptionRule(option.Type, option.Minimum, option.Maximum, option.Weight)).ToArray());

    public JsonObject Info(Account account)
    {
        var info = AccountProgressFragments.Read(account, State)?.AsObject()
            ?? new JsonObject { ["isEnableEpicQuest"] = 1, ["eqList"] = new JsonArray() };
        foreach (var row in info["eqList"]!.AsArray().OfType<JsonObject>())
        {
            if ((int?)row["isComplete"] == 1 || !content.EpicQuests.TryGetValue((int)row["eqi"]!, out var quest) ||
                quest.Condition is not (29 or 30 or 47 or 219 or 220)) continue;
            var hero = FindHero(account, quest.Value1);
            if (hero is null || !higher.Heroes.TryGetValue(hero.CharacterId, out var form)) continue;
            var snapshot = HeroGrowthService.Snapshot(hero);
            var reached = quest.Condition switch
            {
                29 => form.Grade >= quest.Value2,
                30 => (int?)snapshot["aLv"] >= quest.Value2,
                47 => form.Tier >= quest.Value2,
                219 => snapshot["skill"] is JsonArray { Count: > 6 } skills &&
                    (int)skills[6]! % 100 >= quest.Value2,
                220 => snapshot["equipments"] is JsonArray { Count: >= 4 } equipmentRows &&
                    equipmentRows.Take(4).All(entry => (int?)entry?["id"] is { } id &&
                        equipment.Equipment.TryGetValue(id, out var definition) && definition.Rank >= quest.Value2),
                _ => false,
            };
            if (reached) Advance(row, quest, quest.Target);
        }
        return info;
    }

    public static EpicCollectionState Collection(Account account) =>
        new(ReadList(account, CollectionParts), ReadList(account, CollectionClaims));

    public static JsonArray SpecialIcons(Account account) => ReadList(account, "repIconList");

    public JsonArray DeluxeClaims(Account account)
    {
        var claims = ReadList(account, "eqsrList");
        var known = claims.OfType<JsonObject>().Select(row => (int?)row["eqgi"]).ToHashSet();
        foreach (var row in Info(account)["eqList"]!.AsArray().OfType<JsonObject>())
        {
            var group = (int)row["eqgi"]!;
            if (known.Add(group))
                claims.Add(new JsonObject { ["eqgi"] = group, ["eqarl"] = new JsonArray() });
        }
        return claims;
    }

    private static JsonArray ReadList(Account account, string name) =>
        AccountProgressFragments.Read(account, name)?.AsArray() ?? new JsonArray();

    public Task<JsonObject?> ClaimAdditionalHeroAsync(AccountSession session, int group,
        Func<JsonObject, long, JsonObject> respond, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "additional-hero", fingerprint: null, (account, now) =>
        {
            var conditions = content.EpicConditionalHeroes[group];
            if (conditions.FirstOrDefault() is not { } rule ||
                !higher.Heroes.TryGetValue(rule.Reward, out var target)) return null;
            // Ownership is the original client's claim marker. Return the current
            // hero on a retry so the callback never reapplies its older rank.
            if (FindHero(account, target.Group) is { } owned)
                return respond(HeroGrowthService.Snapshot(owned), now);

            foreach (var condition in conditions)
            {
                var hero = FindHero(account, condition.HeroGroup);
                if (hero is null || !higher.Heroes.TryGetValue(hero.CharacterId, out var form) ||
                    form.Grade < condition.Grade || form.Tier < condition.Tier || hero.Level < condition.Level ||
                    ((int?)JsonNode.Parse(hero.DetailsJson)?["aLv"] ?? 0) < condition.Mastery)
                    return null;
            }

            return heroRewards.Recruit(account, rule.Reward, now)?.Hero is { } recruited
                ? respond(recruited, now) : null;
        }, cancellationToken);

    public Task<JsonObject?> ClaimDeluxeAsync(AccountSession session, int group, int? questId, string? fingerprint,
        Func<Account, WarMissionRewards, long, JsonObject> respond, CancellationToken cancellationToken) =>
        ExecuteAsync(session, questId is null ? "deluxe-all" : "deluxe", fingerprint, (account, now) =>
        {
            if (!content.EpicChapters.TryGetValue(group, out var chapter) || chapter.DeluxeAbility <= 0 ||
                !WarPaidEntitlement.OwnsAbility(account, chapter.DeluxeAbility, now) ||
                Active(Info(account), group) is not { } active || !firstQuests.TryGetValue(group, out var first))
                return null;

            var saved = ReadList(account, "eqsrList");
            var row = saved.OfType<JsonObject>().SingleOrDefault(value => (int?)value["eqgi"] == group);
            var claimed = row?["eqarl"]?.AsArray() ?? new JsonArray();
            var taken = claimed.Select(value => (int)value!).ToHashSet();
            var candidates = new List<EpicQuest>();
            var current = (int)active["eqi"]!;
            var visited = new HashSet<int>();
            EpicQuest? quest = first;
            for (; quest is not null && quest.Id != current && visited.Add(quest.Id);
                 quest = content.EpicQuests.GetValueOrDefault(quest.Next))
                if ((questId is null || quest.Id == questId) && !taken.Contains(quest.Id) &&
                    quest.DeluxeRewards.Count > 0 && quest.DeluxeRewards.All(CanGrant))
                    candidates.Add(quest);
            if (candidates.Count == 0 || (quest?.Id != current && (quest is not null || current != CompleteId)))
                return null;

            var icons = SpecialIcons(account);
            var iconsChanged = false;
            var items = new Dictionary<long, AccountItem>();
            var rewards = candidates.SelectMany(quest => quest.DeluxeRewards).SelectMany(Resolve).ToArray();
            foreach (var reward in rewards)
            {
                if (IsIcon(reward))
                {
                    if (icons.Any(value => (int?)value == reward.Value)) continue;
                    icons.Add(reward.Value);
                    iconsChanged = true;
                }
                else
                    foreach (var item in awards.Grant(account, reward)) items[item.InstanceId] = item;
            }
            foreach (var candidate in candidates) claimed.Add(candidate.Id);
            if (row is null) saved.Add(new JsonObject { ["eqgi"] = group, ["eqarl"] = claimed });
            else if (row["eqarl"] is null) row["eqarl"] = claimed;
            AccountProgressFragments.Save(account, "eqsrList", saved);
            if (iconsChanged) AccountProgressFragments.Save(account, "repIconList", icons);
            return respond(account, new(rewards, items.Values.ToArray()), now);

            bool IsIcon(WarReward reward) => reward.Type == 100 && content.SpecialIcons.Contains(reward.Value);
            bool CanGrant(WarReward reward) => IsIcon(reward) || awards.CanResolve(reward);
            IEnumerable<WarReward> Resolve(WarReward reward) => IsIcon(reward) ? [reward] : awards.Resolve(reward);
        }, cancellationToken);

    internal EpicPartDrop? RollCollectionPart(Account account, WarStage stage, Func<int, int> draw)
    {
        if (!stage.IsEpicQuest ||
            content.EpicCollectionSources.GetValueOrDefault((stage.Type, stage.Chapter)) is not { Length: > 0 } pool ||
            draw(100) >= content.EpicMaterialDropPercent) return null;
        var part = pool[draw(pool.Length)];
        var parts = ReadList(account, CollectionParts);
        var row = parts.OfType<JsonObject>().SingleOrDefault(x => (int?)x["partsID"] == part);
        if (row is null) parts.Add(new JsonObject { ["partsID"] = part, ["qty"] = 1 });
        else row["qty"] = checked((int)row["qty"]! + 1);
        AccountProgressFragments.Save(account, CollectionParts, parts);
        return new(part, 1);
    }

    public Task<JsonObject?> ClaimCollectionAsync(AccountSession session, int collection, string? fingerprint,
        Func<Account, int, EpicCollectionState, long, JsonObject> respond, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "collection", fingerprint, (account, now) =>
        {
            var state = Collection(account);
            var reward = content.EpicCollectionRewards.GetValueOrDefault(collection);
            if (reward is null || !content.EpicCollectionParts.Contains(collection) ||
                state.Claimed.Any(id => (int?)id == collection) ||
                !content.EpicCollectionParts[collection].All(part => state.Parts.OfType<JsonObject>().Any(row =>
                    (int?)row["partsID"] == part.Id && (int?)row["qty"] >= part.RequiredQuantity)))
                return null;

            var mailReward = new MailReward(reward.Type, reward.Value, reward.Quantity);
            if (!mailbox.SupportsShopReward(mailReward)) return null;
            mailbox.QueueGift(account, now, mailReward);
            state.Claimed.Add(collection);
            AccountProgressFragments.Save(account, CollectionClaims, state.Claimed);
            return respond(account, collection, state, now);
        }, cancellationToken);

    public Task<JsonObject?> StartAsync(AccountSession session, int group, string? fingerprint,
        Func<Account, EpicQuestChange, long, JsonObject> respond, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "start", fingerprint, (account, now) =>
        {
            if (!content.EpicChapters.TryGetValue(group, out var chapter) ||
                !firstQuests.TryGetValue(group, out var first)) return null;
            var info = Info(account);
            if (Active(info, group) is not null) return respond(account, new(new([], [])), now);
            var allowed = chapter.OpenType switch
            {
                1 => true,
                2 => WarPaidEntitlement.OwnsAbility(account, chapter.Requirement, now),
                3 => account.Characters.Any(hero => higher.Heroes.TryGetValue(hero.CharacterId, out var form) &&
                    form.Group == chapter.Requirement && form.Tier >= chapter.RequiredTier),
                4 => (int?)Active(info, chapter.Requirement)?["eqi"] == CompleteId,
                _ => false,
            };
            if (!allowed) return null;
            JsonObject? hero = null;
            JsonObject? agent = null;
            JsonArray? changedSquad = null;
            if (chapter.StartHero != 0 && higher.Heroes.TryGetValue(chapter.StartHero, out var start) &&
                FindHero(account, start.Group) is null)
            {
                if (content.EpicHeroes.TryGetValue(chapter.StartHero, out var seed))
                {
                    var beforeSquad = squad.Project(account, now);
                    var character = HeroGrowthService.Character(account.Id, seed);
                    account.Characters.Add(character);
                    hero = HeroGrowthService.Snapshot(character);
                    agent = HeroAgentGrowth.Add(account, growth, growth.AgentGrowth[$"{start.Tier}:{start.Grade}"]);
                    changedSquad = squad.Changes(account, now, beforeSquad);
                }
                else if (content.EpicStarterChoices.ContainsKey(chapter.StartHero) &&
                         heroRewards.Grant(account, chapter.StartHero, chapter.StartHero, now) is { } grant)
                {
                    hero = grant.Hero;
                    agent = grant.Agent;
                    changedSquad = grant.SquadProgress;
                }
                else return null;
            }
            info["eqList"]!.AsArray().Add(QuestState(group, first));
            AccountProgressFragments.Save(account, State, info);
            return respond(account, new(new([], []), hero, Squad: changedSquad, Agent: agent), now);
        }, cancellationToken);

    internal bool RecordClear(Account account, int id, int type, int chapter, int count = 1) =>
        RecordProgress(account, content, count, quest => quest.Condition switch
        {
            1 => quest.Value1 == type,
            2 => quest.Value1 == type && quest.Value2 == chapter,
            21 => quest.Value1 == id,
            55 => type == 28 && chapter is >= 1 and <= 4,
            56 => type == 28 && chapter is 5 or 6,
            _ => false,
        });

    internal bool RecordEnergySpend(Account account, long amount) =>
        RecordProgress(account, content, amount, quest => quest.Condition == 83);

    internal IReadOnlyList<int> RecordSearch(Account account, int stageType, Func<int, int> draw)
    {
        if (AccountProgressFragments.Read(account, State) is not JsonObject info) return [];
        var changed = new List<int>();
        foreach (var row in info["eqList"]!.AsArray().OfType<JsonObject>())
        {
            if ((int?)row["isComplete"] == 1 ||
                !content.EpicQuests.TryGetValue((int)row["eqi"]!, out var quest) || quest.Condition != 54 ||
                content.EpicResearch[quest.Value1].SingleOrDefault() is not { Kind: 1 } research ||
                research.SecondItemType != stageType) continue;
            var progress = long.Parse(row["eqv2"]?.ToString() ?? "0", CultureInfo.InvariantCulture);
            if (progress >= research.Target || draw(10_000) >= research.SecondItem) continue;
            row["eqv2"] = (progress + 1).ToString(CultureInfo.InvariantCulture);
            changed.Add(quest.Group);
        }
        if (changed.Count > 0) AccountProgressFragments.Save(account, State, info);
        return changed;
    }

    internal static bool RecordDimensionRewards(Account account, WarContent content, int count) =>
        RecordProgress(account, content, count, quest => quest.Condition == 165);

    internal static bool RecordProgress(Account account, WarContent content, long amount, Func<EpicQuest, bool> matches)
    {
        if (amount <= 0 || AccountProgressFragments.Read(account, State) is not JsonObject info) return false;
        var changed = false;
        foreach (var row in info["eqList"]!.AsArray().OfType<JsonObject>())
        {
            if ((int?)row["isComplete"] == 1 || !content.EpicQuests.TryGetValue((int)row["eqi"]!, out var quest) ||
                !matches(quest))
                continue;
            var current = long.Parse(row["eqv"]!.ToString(), CultureInfo.InvariantCulture);
            Advance(row, quest, checked(current + amount));
            changed = true;
        }
        if (changed) AccountProgressFragments.Save(account, State, info);
        return changed;
    }

    public Task<JsonObject?> ClaimAsync(AccountSession session, int group, string? fingerprint,
        Func<Account, EpicQuestChange, long, JsonObject> respond, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "claim", fingerprint, (account, now) =>
        {
            var info = Info(account);
            var row = Active(info, group);
            if ((int?)row?["isComplete"] != 1 || !content.EpicQuests.TryGetValue((int)row!["eqi"]!, out var quest))
                return null;
            var heroReward = quest.Rewards.FirstOrDefault(reward => reward.Type is >= 201 and <= 206);
            var fixedRewards = quest.Rewards.Where(reward => reward.Type is < 201 or > 206).ToArray();
            if (fixedRewards.Any(reward => reward.Type == 307
                    ? reward.Quantity <= 0 || !mailbox.SupportsSelector(reward.Value)
                    : !awards.CanResolve(reward))) return null;
            var beforeSquad = heroReward is null ? null : squad.Project(account, now);
            JsonObject? hero = null;
            long? representative = null;
            if (heroReward is not null)
            {
                var target = FindHero(account, heroReward.Value);
                if (target is null || !ApplyHeroReward(account, target, heroReward, out hero, out representative))
                    return null;
            }
            var selectedRewards = fixedRewards.SelectMany(awards.Resolve).ToArray();
            var selectors = selectedRewards.Where(reward => reward.Type == 307).ToArray();
            foreach (var reward in selectors)
                for (var index = 0; index < reward.Quantity; index++)
                    mailbox.QueueSelector(account, reward.Value, now);
            var items = selectedRewards.Where(reward => reward.Type != 307)
                .SelectMany(reward => awards.Grant(account, reward))
                .DistinctBy(item => item.InstanceId).ToArray();
            var next = content.EpicQuests.GetValueOrDefault(quest.Next);
            WriteQuest(row, next);
            AccountProgressFragments.Save(account, State, info);
            return respond(account, new(new(selectedRewards, items), hero, representative,
                beforeSquad is null ? null : squad.Changes(account, now, beforeSquad), Mailed: selectors.Length > 0,
                ClaimedHeroReward: heroReward, Agent: hero is null ? null : HeroAgentGrowth.Snapshot(account, growth)), now);
        }, cancellationToken);

    public Task<JsonObject?> ResearchAsync(AccountSession session, int group, IReadOnlyList<long> serials,
        bool useCrystals, string? fingerprint, Func<Account, EpicQuestChange, long, JsonObject> respond,
        CancellationToken cancellationToken) =>
        ExecuteAsync(session, "research", fingerprint, (account, now) =>
        {
            var info = Info(account);
            var row = Active(info, group);
            if (row is null || (int?)row["isComplete"] == 1 ||
                !content.EpicQuests.TryGetValue((int)row["eqi"]!, out var quest) || quest.Condition != 54)
                return null;
            var research = content.EpicResearch[quest.Value1].SingleOrDefault();
            if (research is null) return null;
            var selected = new Dictionary<long, (AccountItem Item, long Amount)>();
            long? crystalCost;
            if (research.Kind == 1)
            {
                var found = long.Parse(row["eqv2"]?.ToString() ?? "0", CultureInfo.InvariantCulture);
                if (!useCrystals && found < research.Target) return null;
                crystalCost = SkipCost(research.Target - found, research.SecondSkipUnits, research.SecondSkipPrice);
            }
            else
            {
                crystalCost = ReserveMaterials(research.ItemType, research.Item, research.Quantity,
                    research.SkipUnits, research.SkipPrice);
                if (research.Target > 0)
                    crystalCost += ReserveMaterials(research.SecondItemType, research.SecondItem, research.Target,
                        research.SecondSkipUnits, research.SecondSkipPrice);
            }
            if (crystalCost is null || crystalCost > 0 &&
                (!useCrystals || !CurrencyChanges.TrySpendCrystals(account, crystalCost.Value))) return null;
            var used = selected.Values.Select(entry => InventoryChanges.Consume(account, entry.Item, entry.Amount)).ToArray();
            Advance(row, quest, quest.Target);
            AccountProgressFragments.Save(account, State, info);
            return respond(account, new(new([], []), Used: used), now);

            long? ReserveMaterials(int type, int itemId, int quantity, int skipUnits, int skipPrice)
            {
                // EPIC_RESEARCH uses reward type 100 for physical items.
                // The owned stack is identified by its catalog ID and serial.
                if (type != 100) return quantity == 0 ? 0 : null;
                long remaining = quantity;
                var first = serials.Select(serial => account.Items.SingleOrDefault(item =>
                    item.InstanceId == serial && item.ItemId == itemId)).OfType<AccountItem>().FirstOrDefault();
                if (first is null && !useCrystals && remaining > 0) return null;
                var stacks = first is null ? [] : account.Items.Where(item => item.ItemId == itemId &&
                        item.ItemType == first.ItemType && item.Quantity > 0)
                    .OrderBy(item => item.InstanceId != first.InstanceId).ThenBy(item => item.InstanceId).ToArray();
                foreach (var item in stacks)
                {
                    if (remaining == 0) break;
                    var reserved = selected.GetValueOrDefault(item.InstanceId).Amount;
                    var take = Math.Min(remaining, item.Quantity - reserved);
                    if (take <= 0) continue;
                    selected[item.InstanceId] = (item, reserved + take);
                    remaining -= take;
                }
                if (!useCrystals && remaining > 0) return null;
                return SkipCost(remaining, skipUnits, skipPrice);
            }
        }, cancellationToken);

    private static long? SkipCost(long missing, int units, int price) => missing <= 0 ? 0 :
        units > 0 && price > 0 ? checked((missing + units - 1) / units * price) : null;

    private bool ApplyHeroReward(Account account, AccountCharacter current, WarReward reward,
        out JsonObject? hero, out long? representative)
    {
        hero = null;
        representative = null;
        if (!higher.Heroes.TryGetValue(current.CharacterId, out var form)) return false;
        var value = HeroGrowthService.Snapshot(current);
        var target = form;
        switch (reward.Type)
        {
            case 201:
                if (current.Level >= reward.Quantity) break;
                if (reward.Quantity > 60)
                {
                    var from = (int?)value["pg"] ?? 0;
                    var next = higher.Potentials.GetValueOrDefault($"{form.Group}:{from + 1}");
                    if (next?.MaximumLevel != reward.Quantity) return false;
                    value["pg"] = from + 1;
                    value["rpup"] = 0;
                }
                value["lv"] = reward.Quantity;
                value["mLv"] = Math.Max((int)value["mLv"]!, reward.Quantity);
                value["exp"] = 0L;
                break;
            case 202:
                if (form.Grade >= reward.Quantity) break;
                target = higher.Heroes.Values.SingleOrDefault(x => x.Group == form.Group && x.Tier == form.Tier &&
                    x.Uniform == form.Uniform && x.Grade == reward.Quantity && x.Visible);
                if (target is null) return false;
                break;
            case 203:
                value["aLv"] = Math.Max((int)value["aLv"]!, reward.Quantity);
                break;
            case 204:
            case 206:
                if (form.Tier >= reward.Quantity) break;
                if (!higher.Heroes.TryGetValue(form.Next, out target) || target.Tier != reward.Quantity) return false;
                break;
            case 205:
                if (!native.AwakeningPaths.TryGetValue(form.Id, out var awakening)) return false;
                var skills = value["skill"]!.AsArray();
                if (!skills.Any(skill => (int)skill! / 100 == awakening.Skill / 100))
                    skills.Add(awakening.Skill / 100 * 100 + reward.Quantity);
                break;
        }
        if (target != form)
        {
            value["id"] = target.Id;
            value["grade"] = target.Grade;
            if (value.ContainsKey("tier")) value["tier"] = target.Tier;
            var skills = value["skill"]!.AsArray().Select(skill => (int)skill!).ToArray();
            var remapped = skills.Select((skill, index) =>
            {
                if (index >= 6 || index >= target.Skills.Count || target.Skills[index] == 0)
                    return (JsonNode?)JsonValue.Create(skill);
                return JsonValue.Create(target.Skills[index] / 100 * 100 + skill % 100);
            }).ToList();
            for (var index = skills.Length; index < Math.Min(target.Skills.Count, 6); index++)
                if (target.Skills[index] > 0) remapped.Add(JsonValue.Create(target.Skills[index]));
            value["skill"] = new JsonArray(remapped.ToArray());
        }
        var replacement = HeroGrowthService.Character(account.Id, value);
        if (replacement.Level > current.Level)
        {
            if (native.NativeAutomaticEquipment.ContainsKey((int)value["equipments"]![0]!["id"]!))
                HeroExperience.UpgradeEquipment(replacement, native.NativeAutomaticEquipment, nativeEquipmentOptions);
            else
                HeroExperience.UpgradeEquipment(replacement, growth.AutomaticEquipment, growth.Options);
        }
        if (current.CharacterId == replacement.CharacterId)
        {
            current.Level = replacement.Level;
            current.Experience = replacement.Experience;
            current.DetailsJson = replacement.DetailsJson;
        }
        else
        {
            representative = HeroIdentityChanges.Replace(account, current, replacement);
            HeroAgentGrowth.Add(account, growth,
                growth.AgentGrowth[$"{target.Tier}:{target.Grade}"] - growth.AgentGrowth[$"{form.Tier}:{form.Grade}"]);
        }
        hero = HeroGrowthService.Snapshot(replacement);
        return true;
    }

    private static AccountCharacter? FindHero(Account account, int group) =>
        account.Characters.SingleOrDefault(hero => (int)JsonNode.Parse(hero.DetailsJson)!["gid"]! == group);

    private static JsonObject? Active(JsonObject info, int group) =>
        info["eqList"]!.AsArray().OfType<JsonObject>().SingleOrDefault(row => (int?)row["eqgi"] == group);

    private static JsonObject QuestState(int group, EpicQuest quest)
    {
        var row = new JsonObject { ["eqgi"] = group };
        WriteQuest(row, quest);
        return row;
    }

    private static void WriteQuest(JsonObject row, EpicQuest? quest)
    {
        row["eqi"] = quest?.Id ?? CompleteId;
        row["eqcv"] = quest?.Target ?? 0;
        row["eqv"] = "0";
        row["eqv2"] = "0";
        row["isComplete"] = 0;
    }

    private static void Advance(JsonObject row, EpicQuest quest, long number)
    {
        row["eqv"] = Math.Min(number, quest.Target).ToString(CultureInfo.InvariantCulture);
        row["isComplete"] = number >= quest.Target ? 1 : 0;
    }

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string? fingerprint,
        Func<Account, long, JsonObject?> run, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : $"epic:{operation}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            if (run(account, now) is not { } result) return null;
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, cancellationToken);
}
