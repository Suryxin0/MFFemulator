using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record HeroPromotionTicketResult(long Now, InventoryAmount Ticket, JsonObject Hero,
    JsonObject Agent, long? Representative, bool IsTranscendence);

public sealed class HeroPromotionTicketService(IHeroGrowthAccountStore accounts, ItemIndexContent items,
    HigherGrowthContent higher, HeroGrowthContent basic, HeroClosureContent closure, EquipmentContent equipment,
    SkillContent skills)
{
    private readonly IReadOnlyDictionary<int, ItemDefinition> tickets = items.Items
        .Where(x => Handles(x.ItemType)).ToDictionary(x => x.ItemId);
    private readonly IReadOnlyDictionary<int, int> maximumSkills = skills.Transitions.Values
        .GroupBy(x => x.Before / 100).ToDictionary(x => x.Key, x => x.Max(y => y.After));

    public static bool Handles(int type) => type is 314 or 315 or 327 or 328 or 330 or 338 or 339
        or 342 or 343 or 344 or 345;

    public Task<HeroPromotionTicketResult?> UseAsync(AccountSession session, int itemType, long serial, int group,
        long? heroId, string? clientKey, CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<HeroPromotionTicketResult>(session, async (account, receipts, now, token) =>
        {
            if (!Handles(itemType)) return null;
            var key = $"promotionTicket:{itemType}:{serial}:{group}:{heroId}:" +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientKey ?? "")));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonSerializer.Deserialize<HeroPromotionTicketResult>(previous.ValueJson, JsonSerializerOptions.Web);
            var item = account.Items.SingleOrDefault(x => x.InstanceId == serial);
            if (item is null || item.ItemType != itemType || item.Quantity <= 0
                || !tickets.TryGetValue(item.ItemId, out var ticket) || ticket.ItemType != itemType)
                return null;
            var hero = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == group);
            if (hero is null || (heroId.HasValue && heroId.Value != hero.CharacterId)
                || !higher.Heroes.TryGetValue(hero.CharacterId, out var from) || from.Group != group
                || from.Tier != ticket.UseValue || !from.Visible || from.Grade != 6
                || !higher.Heroes.TryGetValue(from.Next, out var to) || !to.Visible
                || to.Tier != from.Tier + 1 || to.Group != group || to.Uniform != from.Uniform || to.Grade != from.Grade)
                return null;
            var value = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            if ((int?)value["grade"] != from.Grade || value["skill"] is not JsonArray learned || learned.Count < 6)
                return null;

            var transcendence = itemType == 330;
            var advanced = itemType is 315 or 328 or 339 or 343 or 345;
            var premium = itemType is 338 or 339 or 344 or 345;
            if (!premium && HeroGrowTypes.StartTier(from.GrowType) != 1) return null;
            if (!transcendence && from.Tier == 2 && (to.PotentialAwaken == 1 || HeroGrowTypes.IsEpicQuest(from.GrowType)))
                return null;

            int GradeCap(int band) => higher.PotentialLimits[band - 1];
            int GearRank(int tier) => higher.Constants[tier switch
            {
                1 => "REQ_POTENTIAL_SEARCH_GEAR", 2 => "REQ_INFINITY_UPGRADE_GEAR", _ => "REQ_INFINITY_UPGRADE_GEAR_TIER4",
            }];
            int Potential(int tier) => tier > 1 ? GradeCap(tier - 1) : 0;
            int RequiredLevel(int tier) => higher.Constants[tier switch
            {
                1 => "REQ_POTENTIAL_SEARCH_LEVEL", 2 => "REQ_INFINITY_UPGRADE_LEVEL", _ => "REQ_INFINITY_UPGRADE_LEVEL_TIER4",
            }];
            var mastery = higher.Constants["REQ_POTENTIAL_SEARCH_MASTERY"];
            var capLevel = RequiredLevel(from.Tier);
            if (!advanced && !transcendence)
            {
                if (((int?)value["aLv"] ?? 0) < mastery || hero.Level < capLevel || !HasRanks(value, group, GearRank(from.Tier))
                    || ((int?)value["pg"] ?? 0) < Potential(from.Tier)
                    || (from.Tier == 3 && !HigherGrowthService.TierFourSkillsReady(value, from,
                        higher.Constants["REQ_INFINITY_UPGRADE_SKILL_TIER4"])))
                    return null;
            }
            if (advanced && from.Tier > 1 &&
                (hero.Level < RequiredLevel(from.Tier - 1) || !HasRanks(value, group, GearRank(from.Tier - 1)) ||
                 ((int?)value["aLv"] ?? 0) < mastery)) return null;

            var resultingLevel = hero.Level;
            var resultingExp = hero.Experience;
            if (transcendence)
            {
                if (from.GrowType is not (1 or 4) || !closure.AwakeningPaths.TryGetValue(from.Id, out var path)
                    || path.Target != to.Id || hero.Level < RequiredLevel(1)
                    || ((int?)value["aLv"] ?? 0) < mastery || !HasRanks(value, group, GearRank(1))
                    || !higher.Potentials.TryGetValue($"{group}:{GradeCap(1)}", out var potential)
                    || (int?)value["psp"] == potential.SearchPoints)
                    return null;
                resultingLevel = potential.MaximumLevel; resultingExp = 0;
                if (!CompleteRank(value, group, GearRank(2))) return null;
                value["pg"] = GradeCap(1); value["mLv"] = resultingLevel; value["psp"] = 0; value["rpup"] = 0;
                if (learned.Count == 6) learned.Add(path.Skill);
                learned[6] = path.Skill / 100 * 100 + closure.AwakeSkillCap;
            }
            else if (advanced)
            {
                if (from.Tier > 1 && !higher.Potentials.ContainsKey($"{group}:{Potential(from.Tier)}"))
                    return null;
                if (!CompleteRank(value, group, GearRank(from.Tier))) return null;
                resultingLevel = capLevel; resultingExp = 0; value["mLv"] = capLevel; value["aLv"] = mastery;
                if (from.Tier > 1)
                { value["pg"] = Potential(from.Tier); value["psp"] = 0; value["rpup"] = 0; }
            }

            if (to.Skills.Count < 6 || to.Skills.Take(6).Any(x => x <= 0)) return null;
            for (var i = 0; i < 6; i++)
            {
                var previousSkill = (int)learned[i]!;
                var targetBase = to.Skills[i] / 100;
                var withLevel = targetBase * 100 + previousSkill % 100;
                if (advanced && from.Tier == 3)
                    withLevel = Math.Max(withLevel, maximumSkills.GetValueOrDefault(targetBase));
                learned[i] = withLevel;
            }
            if (advanced && from.Tier == 3 && from.PotentialAwaken == 1)
            {
                if (from.Skills.Count < 9 || from.Skills[8] <= 0) return null;
                var awakened = from.Skills[8] / 100 * 100 + closure.AwakeSkillCap;
                if (learned.Count == 6) learned.Add(awakened); else learned[6] = awakened;
            }

            var replacement = new AccountCharacter { AccountId = account.Id, CharacterId = to.Id,
                Level = resultingLevel, Experience = resultingExp, DetailsJson = value.ToJsonString() };
            var representative = HeroIdentityChanges.Replace(account, hero, replacement);
            var a = HeroAgentGrowth.Add(account, basic, basic.AgentGrowth[$"{to.Tier}:{to.Grade}"] - basic.AgentGrowth[$"{from.Tier}:{from.Grade}"]);
            var change = InventoryChanges.Consume(account, item, 1);
            var result = new HeroPromotionTicketResult(now, change, HeroGrowthService.Snapshot(replacement),
                a, representative, transcendence);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key,
                ValueJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
            return result;
        }, cancellationToken);

    private bool HasRanks(JsonObject value, int group, int rank) => value["equipments"] is JsonArray rows
        && Enumerable.Range(1, 4).All(slot => rows.Any(x => (int?)x?["id"] is { } id
            && equipment.Equipment.TryGetValue(id, out var gear) && gear.Group == group && gear.Slot == slot
            && gear.Rank >= rank));

    private bool CompleteRank(JsonObject value, int group, int rank)
    {
        if (value["equipments"] is not JsonArray rows) return false;
        foreach (var slot in Enumerable.Range(1, 4))
        {
            var gear = rows.SingleOrDefault(x => (int?)x?["type"] == slot)?.AsObject();
            if (gear is null || (int?)gear["id"] is not { } id || !equipment.Equipment.TryGetValue(id, out var current)
                || current.Group != group || current.Slot != slot) return false;
            while (current.Rank < rank)
            {
                if (!equipment.Transitions.TryGetValue(current.Id, out var step)
                    || !equipment.Equipment.TryGetValue(step.Target, out var next)
                    || next.Group != group || next.Slot != slot || next.Rank != current.Rank + 1)
                    return false;
                EquipmentRankChanges.Advance(gear, next, equipment, RandomNumberGenerator.GetInt32);
                current = next;
            }
        }
        return true;
    }
}
