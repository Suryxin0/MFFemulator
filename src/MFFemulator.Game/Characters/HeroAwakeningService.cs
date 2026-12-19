using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record HeroAwakeningResult(string Operation, long Now, JsonObject Hero,
    IReadOnlyList<InventoryAmount> Items, JsonObject Ugi, JsonObject Aro, long? RepresentativeHero,
    JsonArray? SquadProgress = null);

public sealed class HeroAwakeningService(IHeroGrowthAccountStore accounts, HeroClosureContent content,
    HigherGrowthContent higher, HeroGrowthContent basic, EquipmentContent equipment, SquadService? squads = null)
{
    public const string Unlock = "PotentialAwakenigUnlock";
    public const string Enhance = "EnchantAwakenSkill";
    public const string Transcend = "PotentialAwakeningHeroTierUp";

    public Task<HeroAwakeningResult?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> p, CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<HeroAwakeningResult>(session, async (account, receipts, now, token) =>
        {
            if (!long.TryParse(p.GetValueOrDefault("heroID"), out var heroId)
                || !int.TryParse(p.GetValueOrDefault("heroGroupID"), out var group)
                || !p.TryGetValue("isn", out var encoded)
                || !content.AwakeningPaths.TryGetValue(heroId, out var path))
                return null;
            var key = "heroAwakening:" + operation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(p.Where(pair => pair.Key != "uID").OrderBy(pair => pair.Key)))));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonSerializer.Deserialize<HeroAwakeningResult>(previous.ValueJson, JsonSerializerOptions.Web);
            var hero = account.Characters.SingleOrDefault(x => x.CharacterId == heroId);
            if (hero is null || !higher.Heroes.TryGetValue(heroId, out var row) || row.Group != group) return null;
            var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            if ((int?)details["gid"] != group || hero.Level < content.AwakeningLevel
                || ((int?)details["pg"] ?? 0) < higher.PotentialLimits[0]
                || ((int?)details["aLv"] ?? 0) < higher.Constants["REQ_POTENTIAL_SEARCH_MASTERY"]
                || details["skill"] is not JsonArray skills || skills.Count is not (6 or 7))
                return null;

            if (!GrowthMaterials.TryDecode(encoded, out var wire) || !GrowthMaterials.TrySerials(wire, out var serials)) return null;
            HigherTierRule[] cost;
            int? newSkill = null;
            if (operation == Unlock && skills.Count == 6)
            {
                newSkill = path.Skill;
                cost = [content.AwakeningPrices[$"{group}:1"]];
            }
            else if (operation == Enhance && skills.Count == 7 &&
                GrowthMaterials.TryDecode(p.GetValueOrDefault("skillIDs"), out var skillWire))
            {
                var pair = skillWire.Split('-');
                if (pair.Length != 2 || !int.TryParse(pair[0], out var from) || !int.TryParse(pair[1], out var to)
                    || (int?)skills[6] != from || from / 100 != path.Skill / 100 || to / 100 != from / 100
                    || from < path.Skill || to <= from || to % 100 > content.AwakeSkillCap) return null;
                cost = Enumerable.Range(from + 1, to - from).Select(id => content.AwakenedSkillPrices[id]).ToArray();
                newSkill = to;
            }
            else if (operation == Transcend && skills.Count == 7 &&
                (int?)skills[6] == path.Skill / 100 * 100 + content.AwakeSkillCap &&
                HasGear(details, group, higher.Constants["REQ_INFINITY_UPGRADE_GEAR"]))
                cost = [content.AwakeningPrices[$"{group}:2"]];
            else return null;

            var selected = GrowthMaterials.SelectMaterials(account, serials, cost.SelectMany(x => x.Materials));
            if (selected is null) return null;
            var changes = selected.Select(x => InventoryChanges.Consume(account, x.Item, x.Amount)).ToArray();
            CurrencyChanges.Spend(account, "gcoin", cost.Sum(x => x.Coin));

            long? representative = null;
            var before = operation == Transcend ? squads?.Project(account, now) : null;
            if (operation == Transcend)
            {
                var target = higher.Heroes[path.Target];
                for (var i = 0; i < 6; i++)
                    skills[i] = target.Skills[i] / 100 * 100 + (int)skills[i]! % 100;
                var newHero = new AccountCharacter { AccountId = account.Id, CharacterId = target.Id,
                    Level = hero.Level, Experience = hero.Experience, DetailsJson = details.ToJsonString() };
                representative = HeroIdentityChanges.Replace(account, hero, newHero);
                HeroAgentGrowth.Add(account, basic, basic.AgentGrowth[$"3:{row.Grade}"] - basic.AgentGrowth[$"2:{row.Grade}"]);
                hero = newHero;
            }
            else
            {
                if (operation == Unlock) skills.Add(newSkill!.Value); else skills[6] = newSkill!.Value;
                hero.DetailsJson = details.ToJsonString();
            }

            var result = new HeroAwakeningResult(operation, now, HeroGrowthService.Snapshot(hero), changes,
                CurrencyChanges.Project(account), HeroAgentGrowth.Snapshot(account, basic), representative,
                squads?.Changes(account, now, before));
            receipts.Add(new HeroGrowthReceipt { RequestKey = key,
                ValueJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
            return result;
        }, cancellationToken);

    private bool HasGear(JsonObject hero, int group, int rank) =>
        hero["equipments"] is JsonArray gears && Enumerable.Range(1, 4).All(slot => gears.Any(x =>
            (int?)x?["id"] is { } id && equipment.Equipment.TryGetValue(id, out var gear)
            && gear.Group == group && gear.Slot == slot && gear.Rank >= rank));
}
