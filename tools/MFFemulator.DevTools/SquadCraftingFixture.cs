using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

internal static class SquadCraftingFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, string directory,
        HigherGrowthContent heroes, HeroGrowthContent growth, ItemIndexContent inventory)
    {
        string Content(string name) => Path.Combine(directory, name);
        var squads = SquadContent.Load(Content("squad-content.json"), heroes, inventory);
        var crafting = CraftingContent.Load(Content("crafting-content.json"), inventory);
        var equipment = EquipmentContent.Load(Content("equipment-content.json"));
        var definitions = inventory.Items.ToDictionary(x => x.ItemId);
        var first = squads.Groups[1].Achievements[0];
        const string name = "squad-crafting";
        var id = await accounts.CreateAsync("[DEV ONLY] " + name);
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        await accounts.ExecuteAsync(session, (account, now) =>
        {
            foreach (var member in first.Members)
            {
                var form = heroes.Heroes.Values.First(x => x.Group == member && x.Uniform == 0 &&
                    x.Tier == first.Threshold && x.Grade == 6);
                var value = growth.Summons[member].Hero.DeepClone().AsObject();
                value["grade"] = form.Grade;
                value["aLv"] = 6;
                value["mLv"] = 60;
                value["skill"] = new JsonArray(form.Skills.Take(6).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                foreach (var node in value["equipments"]!.AsArray())
                {
                    var gear = node!.AsObject();
                    var slot = (int)gear["type"]!;
                    gear["id"] = equipment.Equipment.Values.Single(x => x.Group == member && x.Slot == slot && x.Rank == 1).Id;
                }
                var previous = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == member);
                foreach (var field in new[] { "id", "lv", "exp" }) value.Remove(field);
                var hero = new AccountCharacter
                {
                    AccountId = id, CharacterId = form.Id, DetailsJson = value.ToJsonString(), Level = 60,
                };
                if (previous is null) account.Characters.Add(hero);
                else HeroIdentityChanges.Replace(account, previous, hero);
            }

            var profile = account.Progress.Single(x => x.Name == "accountInfo");
            var profileData = JsonNode.Parse(profile.ValueJson)!;
            profileData["sLv"] = 70;
            profile.ValueJson = profileData.ToJsonString();
            var story = account.Progress.Single(x => x.Name == "stagePlayInfo");
            var storyData = JsonNode.Parse(story.ValueJson)!;
            var clears = storyData["stageClearInfo"]!.AsArray();
            if (!clears.Any(x => (int?)x?["id"] == crafting.UnlockStage))
                clears.Add(new JsonObject { ["id"] = crafting.UnlockStage, ["cc"] = 1, ["br"] = 3 });
            story.ValueJson = storyData.ToJsonString();
            CurrencyChanges.Add(account, "gcoin", 30_000_000);
            CurrencyChanges.Add(account, "gcashFree", 5_000);

            IReadOnlyList<AccountItem> Add(int itemId, int quantity)
            {
                var item = definitions[itemId];
                return InventoryChanges.Add(account, itemId, item.ItemType, item.MaxStack, quantity);
            }
            foreach (var token in squads.Groups.Values.Select(x => x.Token).Append(squads.CommonToken)) Add(token, 500);
            var eventRecipe = crafting.Recipes.Values.Single(x => crafting.HeroChoices.ContainsKey(x.RewardValue));
            var materialIds = crafting.Recipes.Values.Where(x => x.Group == eventRecipe.Group ||
                    x.ExchangeId is 1000001 or 2000001)
                .SelectMany(x => x.Materials[1]).Where(x => !x.NeedsSelection).SelectMany(x => x.ItemIds)
                .Concat(crafting.Levels.Values.SelectMany(x => x.Materials).Select(x => x.ItemId)).Distinct();
            foreach (var item in materialIds) Add(item, 3_000);

            var title = Convert.ToBase64String(Encoding.UTF8.GetBytes("测试档制作活动"));
            var testEvent = new JsonObject
            {
                ["eventType"] = 52, ["eventNo"] = 1, ["eventValue"] = eventRecipe.Group,
                ["title"] = title, ["msg"] = title, ["sTime"] = now - 60, ["eTime"] = now + 30 * 86_400,
                ["dsh"] = 0, ["dsm"] = 0, ["deh"] = 23, ["dem"] = 59, ["ewd"] = "1,2,3,4,5,6,7",
            };
            account.Progress.Add(new AccountProgress { AccountId = id, Name = "developmentConverterEvent", ValueJson = testEvent.ToJsonString() });
            account.Progress.Add(new AccountProgress
            {
                AccountId = id, Name = "developmentScenario",
                ValueJson = new JsonObject
                {
                    ["name"] = name, ["synthetic"] = true,
                    ["notice"] = "Artificial hero roster, shield-lab unlock, materials, and converter event for testing only.",
                }.ToJsonString(),
            });
            return new JsonObject();
        });
        var state = await accounts.LoadGameAccountAsync(session) ?? throw new InvalidOperationException("Missing fixture account.");
        var sample = state.Characters.First(x => first.Members.Contains(heroes.Heroes[x.CharacterId].Group));
        return new(id, name, first.Threshold, sample.Level, 0, 1, sample.CharacterId);
    }
}
