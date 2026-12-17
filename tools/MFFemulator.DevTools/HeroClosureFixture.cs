using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

// The fixture creates test-only protagonists and resources. No runtime
// service is involved, and source player saves are never accepted.
internal static class HeroClosureFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, HigherGrowthContent higher,
        HeroClosureContent closure, HeroGrowthContent basic, EquipmentContent equipment, HeroTypeContent types,
        ItemIndexContent index)
    {
        const string name = "hero-closure";
        var id = await accounts.CreateAsync("[DEV ONLY] " + name);
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        const long mainHero = 1000926;
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            account.Characters.Clear();
            void AddHero(long heroId, int level, int potential, int mastery, int gearRank)
            {
                var form = higher.Heroes[heroId];
                account.Characters.RemoveAll(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == form.Group);
                var details = basic.Summons[9].Hero.DeepClone().AsObject();
                foreach (var field in new[] { "id", "lv", "exp" }) details.Remove(field);
                details["gid"] = form.Group; details["grade"] = form.Grade; details["aLv"] = mastery;
                details["pg"] = potential; details["psp"] = 0; details["rpup"] = 0;
                details["mLv"] = Math.Max(form.MaximumLevel, level);
                details["skill"] = new JsonArray(form.Skills.Take(6).Where(x => x > 0)
                    .Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
                foreach (var node in details["equipments"]!.AsArray())
                {
                    var equipped = node!.AsObject(); var slot = (int)equipped["type"]!;
                    equipped["gid"] = form.Group;
                    var options = new List<string>();
                    int? inherited = null;
                    var steps = equipment.Equipment.Values.Where(x => x.Group == form.Group && x.Slot == slot && x.Rank <= gearRank)
                        .OrderBy(x => x.Rank).ToArray();
                    foreach (var step in steps.Where(x => x.OptionGroup != 0))
                    {
                        var option = inherited is { } type ? equipment.Options[step.OptionGroup].Single(x => x.Type == type)
                            : equipment.Options[step.OptionGroup][0];
                        inherited = option.Type; options.Add($"{step.OptionGroup}-{option.Type}-{option.Minimum}");
                    }
                    equipped["id"] = steps[^1].Id; equipped["opt"] = string.Join(',', options);
                }
                account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id,
                    Level = level, DetailsJson = details.ToJsonString() });
            }

            AddHero(mainHero, 70, 6, 6, 25); // materials awakening
            AddHero(1001726, 60, 0, 6, 20); // transcendence voucher
            AddHero(1019901, 1, 0, 0, 0);   // Silver Surfer: native T2, not Epic Quest
            AddHero(1024101, 1, 0, 0, 0);   // native T3
            AddHero(1001306, 60, 0, 6, 20); // ordinary T1 to T2 voucher
            AddHero(1000126, 60, 1, 6, 5);  // ordinary equipment wallet/type tests
            if (account.Progress.SingleOrDefault(x => x.Name == "costumeInfo") is { } costumes)
                costumes.ValueJson = "[]";
            var profile = account.Progress.Single(x => x.Name == "accountInfo");
            var p = JsonNode.Parse(profile.ValueJson)!.AsObject();
            p["heroID"] = new JsonArray(Enumerable.Range(0, 15).Select(i => (JsonNode)JsonValue.Create(i == 0 ? mainHero : 0L)!).ToArray());
            p["repHeroId"] = mainHero; p["curDeckNo"] = 1; p["startIdx"] = new JsonArray(0, 0, 0, 0, 0);
            profile.ValueJson = p.ToJsonString();
            var stage = account.Progress.Single(x => x.Name == "stagePlayInfo");
            var progress = JsonNode.Parse(stage.ValueJson)!.AsObject();
            progress["stageClearInfo"] = new JsonArray(new JsonObject
                { ["id"] = types.UnlockConditions["UNLOCK_TYPEKIT_STAGE"], ["cc"] = 1, ["br"] = 3 });
            stage.ValueJson = progress.ToJsonString();
            account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "developmentScenario",
                ValueJson = new JsonObject { ["name"] = name, ["synthetic"] = true }.ToJsonString() });
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 100_000_000;
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = 10_000;
            account.Balances.Single(x => x.Resource == "gcashPay").Amount = 500;
            account.Items.Clear();
            var need = closure.AwakeningPrices.Where(x => x.Key.StartsWith("9:", StringComparison.Ordinal))
                .SelectMany(x => x.Value.Materials).Select(x => x.Id)
                .Concat(closure.AwakenedSkillPrices.Where(x => x.Key / 100 == closure.AwakeningPaths[mainHero].Skill / 100)
                    .SelectMany(x => x.Value.Materials).Select(x => x.Id))
                .Concat(closure.NativeRanks.Values.Where(x => x.HeroGroupId is 199 or 241).Select(x => x.MapId))
                .Concat(closure.NativeMasteries.Where(x => x.Key.StartsWith("199:", StringComparison.Ordinal)
                    || x.Key.StartsWith("241:", StringComparison.Ordinal)).Select(x => x.Value.MaterialId))
                .Concat(closure.NativeMaterials.Keys.Select(x => int.Parse(x.Split(':')[1])))
                .Concat(types.Rules.Values.Select(x => x.MaterialId))
                .Concat(equipment.Transitions.Where(x => equipment.Equipment[x.Key].Group == 1)
                    .SelectMany(x => x.Value.Materials).Select(x => x.Id))
                .Append(1000002).ToHashSet();
            foreach (var item in index.Items.Where(x => need.Contains(x.ItemId) || HeroPromotionTicketService.Handles(x.ItemType)
                || x.ItemType is 320 or 321 or 336 or 337))
            {
                var quantity = need.Contains(item.ItemId)
                    ? (item.MaxStack == 999 ? 100_000 : checked(item.MaxStack * 2)) : 2;
                InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack, quantity);
            }
            return new JsonObject();
        });
        return new(id, name, 2, 70, 6, 25, mainHero);
    }
}
