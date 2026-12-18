using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

internal static class AccountProgressionFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, SwordContent swords,
        EmblemContent emblems, JarvisContent jarvis, ItemIndexContent index)
    {
        const string name = "account-progression";
        var id = await accounts.CreateAsync("[DEV ONLY] " + name);
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        var definitions = index.Items.ToDictionary(x => x.ItemId);
        var prepared = await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 20_000_000;
            account.Balances.Single(x => x.Resource == "gcashFree").Amount = 10_000;
            IReadOnlyList<AccountItem> Add(int itemId, int count)
            {
                var item = definitions[itemId];
                return InventoryChanges.Add(account, itemId, item.ItemType, item.MaxStack, count);
            }

            Add(swords.BlankId, 25);
            foreach (var rune in swords.RuneWeights.Keys) Add(rune, 500);
            Add(swords.UndoItemId, 10);
            void AddSwords(int form, int count, int level, int element)
            {
                foreach (var sword in Add(form, count))
                {
                    var state = JsonNode.Parse(sword.DetailsJson)!.AsObject();
                    state["enLv"] = level;
                    state["seuCnt"] = 0;
                    state["opt"] = string.Join(',', Enumerable.Range(1, level).Select(slot => swords.RollOption(element, slot, _ => 0)));
                    sword.DetailsJson = state.ToJsonString();
                }
            }
            AddSwords(swords.SwordId, 4, 1, 1);
            AddSwords(swords.SwordId, 4, swords.MaxLevel, 1);
            AddSwords(swords.Forms[1], 4, swords.MaxLevel, 1);
            AddSwords(swords.Forms[2], 3, swords.MaxLevel, 2);

            var first = emblems.Collections.OrderBy(x => x.Key).First();
            var sample = first.Value.Take(12).ToArray();
            var maxLevel = emblems.Levels.Keys.Max();
            var owned = sample.Concat(emblems.Collections.Where(x => x.Key != first.Key).OrderBy(x => x.Key)
                .SelectMany(x => x.Value)).Distinct().ToArray();
            foreach (var material in owned.Select(x => emblems.Emblems[x].MapId).Distinct().Append(9821)) Add(material, 10_000);
            var emblemState = new JsonObject
            {
                ["emblemList"] = new JsonArray(owned.Select(x => (JsonNode?)new JsonObject
                    { ["emblemID"] = x, ["level"] = sample.Contains(x) ? 1 : maxLevel }).ToArray()),
                ["collectionRewardList"] = new JsonArray(),
                ["supportSlot"] = new JsonArray(),
            };

            var chips = jarvis.Chips.Values.GroupBy(x => x.Slot).OrderBy(x => x.Key).Select(x => x.MinBy(c => c.TeamBuffItemId)!).ToArray();
            var chipRows = new JsonArray();
            var chipData = new JsonArray();
            foreach (var chip in chips)
            {
                chipRows.Add(new JsonObject { ["id"] = chip.TeamBuffItemId, ["upgradeLevel"] = 0,
                    ["optionData"] = jarvis.RollOptions(chip.TeamBuffItemId, 0, _ => 0) });
                chipData.Add(new JsonObject { ["dataID"] = chip.MaterialId, ["itemQty"] = 25, ["lockYN"] = 0 });
            }
            foreach (var material in chips.SelectMany(chip => jarvis.Upgrades[chip.TeamBuffItemId])
                .SelectMany(x => x.MaterialIds).Distinct().Where(x => x > 0 && definitions[x].ItemType is not (140 or 141)))
                Add(material, 20_000);
            var jarvisState = new JsonObject { ["teamBuffItemList"] = chipRows, ["teamBuffDataList"] = chipData,
                ["teamBuffPresetList"] = new JsonArray() };

            foreach (var (field, state) in new[]
            {
                ("developmentScenario", new JsonObject { ["name"] = name, ["synthetic"] = true,
                    ["notice"] = "Artificial owned swords, emblems, chips and materials. High emblem levels seed collection claim tests." }),
                (EmblemService.StateField, emblemState),
                (JarvisService.StateField, jarvisState),
            })
                account.Progress.Add(new AccountProgress { AccountId = id, Name = field, ValueJson = state.ToJsonString() });
            return new JsonObject();
        });
        if (prepared is null) throw new InvalidOperationException("Account progression fixture did not persist.");
        var account = await accounts.LoadGameAccountAsync(session) ?? throw new InvalidOperationException("Missing fixture account.");
        var hero = account.Characters.OrderBy(x => x.CharacterId).First();
        return new(id, name, (int?)JsonNode.Parse(hero.DetailsJson)?["tier"] ?? 1, hero.Level, 0, 0, hero.CharacterId);
    }
}
