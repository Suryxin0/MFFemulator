using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Shadowland;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

internal static class ChallengeFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, HigherGrowthContent growth,
        HeroGrowthContent basic, EquipmentContent equipment, IEnumerable<int> entryStages, int floor,
        IReadOnlyList<ShadowlandWin>? previousWins = null)
    {
        const int level = 70;
        const int tier = 3;
        const int rank = 25;
        const int potential = 6;
        var name = previousWins is not null ? "phase39-shadowland-sweep"
            : floor > 0 ? "phase39-late-challenges" : "phase39-challenges";
        var id = await accounts.CreateAsync("[DEV ONLY] " + name);
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        var forms = new[] { 1, 2, 3, 4, 5, 6, 9, 12 }.Select(group => growth.Heroes.Values.Single(hero =>
            hero.Group == group && hero.Tier == tier && hero.Grade == 6 && hero.Uniform == 0)).ToArray();
        await accounts.ExecuteAsync<JsonObject>(session, (account, now) =>
        {
            account.Characters.Clear();
            foreach (var form in forms)
            {
                var hero = basic.Summons[form.Group].Hero.DeepClone().AsObject();
                foreach (var field in new[] { "id", "lv", "exp" }) hero.Remove(field);
                hero["grade"] = form.Grade;
                hero["aLv"] = 6;
                hero["mLv"] = level;
                hero["pg"] = potential;
                hero["psp"] = 0;
                hero["skill"] = new JsonArray(form.Skills.Take(6).Select(skill => (JsonNode)JsonValue.Create(skill)!).ToArray());
                foreach (var gear in hero["equipments"]!.AsArray().OfType<JsonObject>())
                {
                    var slot = (int)gear["type"]!;
                    var candidates = equipment.Equipment.Values.Where(row => row.Group == form.Group &&
                        row.Slot == slot && row.Rank <= rank).OrderBy(row => row.Rank).ToArray();
                    gear["id"] = candidates[^1].Id;
                    gear["ep"] = 0;
                    gear["opt"] = string.Join(',', candidates.Where(row => row.OptionGroup > 0).Select(row =>
                    {
                        var option = equipment.Options[row.OptionGroup][0];
                        return $"{row.OptionGroup}-{option.Type}-{option.Minimum}";
                    }));
                }
                account.Characters.Add(new AccountCharacter
                {
                    AccountId = account.Id, CharacterId = form.Id, Level = level, DetailsJson = hero.ToJsonString(),
                });
            }

            account.Progress.Single(row => row.Name == "costumeInfo").ValueJson = "[]";
            var profileRow = account.Progress.Single(row => row.Name == "accountInfo");
            var profile = JsonNode.Parse(profileRow.ValueJson)!.AsObject();
            profile["heroID"] = new JsonArray(Enumerable.Range(0, 15)
                .Select(slot => (JsonNode)JsonValue.Create(slot < 3 ? forms[slot].Id : 0)!).ToArray());
            profile["repHeroId"] = forms[0].Id;
            profile["startIdx"] = new JsonArray(0, 0, 0, 0, 0);
            profile["curDeckNo"] = 1;
            profileRow.ValueJson = profile.ToJsonString();

            var clears = StoryClearProgress.Project(account);
            foreach (var stage in entryStages.Distinct()) StoryClearProgress.RecordClear(account, clears, stage, 0);
            if (floor > 0)
            {
                clears["slcf"] = floor;
                clears["slhfc"] = floor;
                clears["nwrt"] = ShadowlandService.NextReset(now);
                StoryClearProgress.Save(account, clears);
            }
            if (previousWins is { Count: > 0 })
            {
                var previousFloor = previousWins.Max(win => win.Floor);
                account.Progress.Add(new AccountProgress
                {
                    AccountId = account.Id,
                    Name = "shadowland",
                    ValueJson = new JsonObject
                    {
                        ["reset"] = ShadowlandService.NextReset(now), ["lastFloor"] = 0, ["best"] = previousFloor,
                        ["previousFloor"] = previousFloor, ["wins"] = new JsonArray(), ["used"] = new JsonArray(),
                        ["previousWins"] = JsonSerializer.SerializeToNode(previousWins),
                    }.ToJsonString(),
                });
            }
            CurrencyChanges.Add(account, "gcoin", 5_000_000);
            CurrencyChanges.Add(account, "gcashFree", 15_000);
            account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "developmentScenario",
                ValueJson = new JsonObject { ["name"] = name, ["synthetic"] = true,
                    ["notice"] = "Artificial roster, resources and entry prerequisites. No battle or reward receipts are seeded.",
                    ["stages"] = new JsonArray(entryStages.Select(stage => (JsonNode)JsonValue.Create(stage)!).ToArray()),
                    ["shadowlandFloor"] = floor, ["syntheticPreviousWins"] = JsonSerializer.SerializeToNode(previousWins) }.ToJsonString() });
            return new JsonObject();
        });
        return new(id, name, tier, level, potential, rank, forms[0].Id);
    }
}
