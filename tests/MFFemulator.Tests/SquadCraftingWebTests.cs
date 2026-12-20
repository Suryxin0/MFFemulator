using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task SquadClaimsRealOwnershipThenPersistsBothOptionsAndSpecialAttempts()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T14:00:00Z"));
        string failureWire;
        JsonObject failure;
        await using (var server = fixture.Start(clock, top => top - 1))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var catalog = server.Services.GetRequiredService<SquadContent>();
            var heroes = server.Services.GetRequiredService<HigherGrowthContent>();
            var definitions = server.Services.GetRequiredService<ItemIndexContent>().Items.ToDictionary(x => x.ItemId);
            var group = catalog.Groups[1];
            var first = group.Achievements[0];
            var serials = (await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                foreach (var member in first.Members)
                {
                    var form = heroes.Heroes.Values.First(x => x.Group == member && x.Uniform == 0 &&
                        x.Tier == first.Threshold && x.Grade == 6);
                    account.Characters.RemoveAll(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == member);
                    account.Characters.Add(new AccountCharacter
                    {
                        AccountId = account.Id, CharacterId = form.Id, Level = 60, DetailsJson = $"{{\"gid\":{member}}}",
                    });
                }
                return new[] { Grant(account, definitions[group.Token], 30), Grant(account, definitions[catalog.CommonToken], 24) };
            }))!;
            var login = (await Send(http, session, "Login"))["desc"]!;
            var ready = login[SquadService.Field]![0]!["squadAchievement"]![0]!;
            Assert.Equal(1, (int)ready["state"]!);
            Assert.Equal(first.Members.Order(), ready["completeList"]!.AsArray().Select(x => (int)x!));
            Assert.DoesNotContain((await Read(accounts, session)).Progress, x => x.Name == SquadService.Field);
            var guide = await Send(http, session, "FinishTutorial?tutoID=153&cKey=squad-guide");
            Assert.Contains(guide["desc"]!["tutorials"]!.AsArray(), x => (int?)x == 153);
            const string closeGuide = "FinishTutorial?tutoID=0";
            var closed = await Send(http, session, closeGuide);
            Assert.Equal(0, (int)closed["err"]!);
            Assert.True(JsonNode.DeepEquals(guide["desc"], closed["desc"]));
            Assert.True(JsonNode.DeepEquals(closed, await Send(http, session, closeGuide)));

            var claim = $"GetSquadCollectionAchieveReward?achieveID={first.AchievementId}&cKey=claim-squad";
            var claimed = await Send(http, session, claim);
            Assert.Equal(first.Tokens, (int)claimed["desc"]!["attachedItemList"]![0]!["qty"]!);
            Assert.True(JsonNode.DeepEquals(claimed, await Send(http, session, claim)));
            var unlocked = claimed["desc"]!["updateSquad"]!["squadAchievement"]!;
            Assert.Equal(first.AchievementId, (int)unlocked[0]!["achieveID"]!);
            Assert.Equal(group.Achievements[1].AchievementId, (int)unlocked[1]!["achieveID"]!);
            var choices = unlocked[0]!["optionList"]!.AsArray().Select(x => (int)x!).ToArray();

            var swap = (await Send(http, session,
                $"ChangeSquadCollectionOption?squadID=1&achieveID={first.AchievementId}&optionID={choices[1]}&cKey=switch-squad"))["desc"]!;
            Assert.Equal(choices[1], (int)swap["updateSquad"]!["squadAchievement"]![0]!["equipOption"]!);
            Assert.Equal(catalog.ChangeCrystals, Cash(login) - Cash(swap));
            var leveled = (await Send(http, session, $"LevelUpSquadCollectionOption?squadID=1&achieveID={first.AchievementId}" +
                $"&optionID={choices[1]}&optionSlot=2&targetLevel=5&cKey=level-squad"))["desc"]!;
            var steps = first.Options[2].Skip(1).Take(4).ToArray();
            Assert.Equal(steps[^1].SkillId, (int)leveled["updateSquad"]!["squadAchievement"]![0]!["equipOption"]!);
            Assert.Equal(steps.Sum(x => x.LvupPrice), Gold(swap) - Gold(leveled));
            Assert.Equal(steps.Sum(x => x.LvupRewardQty), (int)leveled["attachedItemList"]![0]!["qty"]!);
            var common = (await Send(http, session, $"UpgradeSquadCollection?squadID=1&isn={serials[1]}&tokenType=1&cKey=common"))["desc"]!;
            Assert.Equal(1, (int)common["newSquadLv"]!);
            Assert.Equal(24 - group.Special[1].LvupPrice, (int)common["tokenInfo"]!["qty"]!);
            var specific = (await Send(http, session, $"UpgradeSquadCollection?squadID=1&isn={serials[0]}&tokenType=0&cKey=specific"))["desc"]!;
            Assert.Equal(2, (int)specific["newSquadLv"]!);
            failureWire = $"UpgradeSquadCollection?squadID=1&isn={serials[1]}&tokenType=1&cKey=failure";
            failure = await Send(http, session, failureWire);
            Assert.Null(failure["desc"]!["newSquadLv"]);
            Assert.Equal(0, (int)failure["desc"]!["tokenInfo"]!["qty"]!);
        }
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(failure, await Send(http, session, failureWire)));
            var login = await Send(http, session, "Login");
            Assert.Equal(2, (int)login["desc"]![SquadService.Field]![0]!["squadLv"]!);
            Assert.Contains(login["desc"]!["tutorials"]!.AsArray(), x => (int?)x == 153);
            Assert.DoesNotContain(login["desc"]!["tutorials"]!.AsArray(), x => (int?)x == 0);
            var other = await accounts.CreateAsync("Other Squad");
            await accounts.SelectAsync(other);
            var otherSession = await accounts.OpenSelectedGameSessionAsync();
            Assert.Equal(0, (int)(await Send(http, otherSession, "Login"))["desc"]![SquadService.Field]![0]!["squadLv"]!);
        }
    }

    [Fact]
    public async Task ConverterUpgradeAndBatchUseTheCapturedOddsAndReplayOnlyOnce()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T14:00:00Z"));
        const int recipeId = 1000001;
        string wire;
        JsonObject first;
        await using (var server = fixture.Start(clock, _ => 0))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var data = server.Services.GetRequiredService<CraftingContent>();
            var defs = server.Services.GetRequiredService<ItemIndexContent>().Items.ToDictionary(x => x.ItemId);
            var recipe = data.Recipes[recipeId];
            var slots = recipe.Materials[1];
            var serials = (await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                var profile = account.Progress.Single(x => x.Name == "accountInfo");
                var state = JsonNode.Parse(profile.ValueJson)!;
                state["sLv"] = 10;
                profile.ValueJson = state.ToJsonString();
                return slots.Select(x => Grant(account, defs[x.ItemIds.Single()], x.Quantity * 6)).ToArray();
            }))!;
            var info = (await Send(http, session, "ExchangeInfo"))["desc"]!;
            Assert.Equal(1, (int)info["machineLV"]!);
            Assert.Equal(data.Recipes.Count, info["exchangeProb"]!.AsArray().Count);
            var beforeStock = (await Read(accounts, session)).Items.Single(x => x.InstanceId == serials[1]).Quantity;
            var machineMaterial = data.Levels[2].Materials[0];
            var upgrade = $"UpgradeShieldMachine?machineID={data.MachineId}&isn={Encode(serials[1].ToString())}&cKey=machine";
            var upgraded = await Send(http, session, upgrade);
            Assert.Equal(2, (int)upgraded["desc"]!["machineLV"]!);
            Assert.Equal(data.Levels[2].ReqGold, Gold(info) - Gold(upgraded["desc"]!));
            var encoded = Encode(string.Join(',', slots.Select((x, i) => $"{serials[i]}-{x.Slot}-{x.Quantity * 2}")));
            wire = $"ExchangeItem?exchangeID={recipeId}&exchangeCnt=2&materialGroupID=1&isUsingCash=0&coin={recipe.CostGold * 2}&cash=0&data={encoded}&cKey=craft-first";
            first = await Send(http, session, wire);
            var history = first["desc"]!["history"]!.AsArray();
            Assert.Equal(2, history.Count);
            Assert.All(history, x => Assert.Equal(2, (int)x!["resultType"]!));
            Assert.Equal(data.Pools[recipe.JackpotRewardValue][0].ItemId, (int)history[0]!["value"]!);
            Assert.Equal(2 * recipe.CostGold, Gold(upgraded["desc"]!) - Gold(first["desc"]!));
            Assert.True(JsonNode.DeepEquals(first, await Send(http, session, wire)));
            var second = await Send(http, session, wire.Replace("craft-first", "craft-second"));
            Assert.Equal(2 * recipe.CostGold, Gold(first["desc"]!) - Gold(second["desc"]!));
            var consumed = (await Read(accounts, session)).Items.Single(x => x.InstanceId == serials[1]);
            Assert.Equal(beforeStock - 4 * slots[1].Quantity - machineMaterial.Quantity, consumed.Quantity);
        }
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var session = await Admin(server).OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(first, await Send(http, session, wire)));
            Assert.Equal(2, (int)(await Send(http, session, "ExchangeInfo"))["desc"]!["machineLV"]!);
        }
    }

    [Fact]
    public async Task ConverterSelectorRollsBackOnReceiptFailureAndRemainsClaimableAfterRestart()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T14:00:00Z"));
        int selected;
        long number;
        await using (var server = fixture.Start(clock, _ => 0))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var data = server.Services.GetRequiredService<CraftingContent>();
            var definitions = server.Services.GetRequiredService<ItemIndexContent>().Items.ToDictionary(x => x.ItemId);
            var recipe = data.Recipes[10019001];
            var materials = recipe.Materials[1];
            selected = server.Services.GetRequiredService<MailboxContent>().Selectors[recipe.RewardValue][0].Value;
            var ids = (await accounts.ExecuteAsync(session.Binding, (account, _) =>
                materials.Select(x => Grant(account, definitions[x.ItemIds.First()], x.Quantity)).ToArray()))!;
            var wire = $"ExchangeItem?exchangeID={recipe.ExchangeId}&exchangeCnt=1&materialGroupID=1&isUsingCash=0&cKey=selector&data=" +
                Encode(string.Join(',', materials.Select((x, i) => $"{ids[i]}-{x.Slot}-{x.Quantity}")));
            await using var db = await server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>().CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER craft_receipt_failure BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture'); END");
            var before = await Read(accounts, session);
            await Send(http, session, wire, HttpStatusCode.BadRequest);
            var after = await Read(accounts, session);
            Assert.Equal(before.Items.Count, after.Items.Count);
            Assert.Equal(0, MailboxService.Count(after, clock.Now.ToUnixTimeSeconds()));
            Assert.Equal(before.Balances.Single(x => x.Resource == "gcoin").Amount, after.Balances.Single(x => x.Resource == "gcoin").Amount);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER craft_receipt_failure");
            var crafted = await Send(http, session, wire);
            Assert.Equal(1, (int)crafted["desc"]!["isSendMail"]!);
            Assert.Equal(1, (int)crafted["desc"]!["exchangeInfo"]!["exchangeLimit"]![0]!["count"]!);
            Assert.True(JsonNode.DeepEquals(crafted, await Send(http, session, wire)));
            var row = Assert.Single((await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray())!;
            number = (long)row["no"]!;
            Assert.Equal(recipe.RewardValue, (int)row["aID"]!);
        }
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var session = await Admin(server).OpenSelectedGameSessionAsync();
            var claim = await Send(http, session, $"AcquireMailItem?mailNo={number}&chosenType=2&pickItemID={selected}&cKey=choose-crafted");
            Assert.Equal(selected, (int)claim["desc"]!["updateItemList"]![0]!["id"]!);
            Assert.Equal(0, (int)claim["desc"]!["unreadMailCount"]!);
        }
    }

    [Fact]
    public async Task ConverterSeparatesDailyAttemptsFromLifetimeSuccessAndCrystalSpending()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T14:00:00Z"));
        await using var server = fixture.Start(clock, upper => upper - 1);
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var data = server.Services.GetRequiredService<CraftingContent>();
        var defs = server.Services.GetRequiredService<ItemIndexContent>().Items.ToDictionary(x => x.ItemId);
        var daily = data.Recipes.Values.First(x => x.ResetType == 1 && x.RewardType == 100 &&
            x.CostCash == 0 && x.UnlockLevel == 1 && x.UnlockType == 0 && x.SuccProb == 10_000 &&
            x.Materials[1].All(m => !m.NeedsSelection));
        var fail = data.Recipes.Values.First(x => x.ResetType == 4 && x.RewardType == 100 && x.SuccProb < 10_000 &&
            x.UnlockLevel == 1 && x.UnlockType == 0 && x.Materials[1].All(m => !m.NeedsSelection));
        async Task<string> Materials(CraftingRecipe recipe)
        {
            var slots = recipe.Materials[1];
            var serials = (await accounts.ExecuteAsync(session.Binding, (account, _) =>
                slots.Select(x => Grant(account, defs[x.ItemIds.Single()], x.Quantity)).ToArray()))!;
            return Encode(string.Join(',', slots.Select((x, i) => $"{serials[i]}-{x.Slot}-{x.Quantity}")));
        }

        async Task<JsonNode> Exchange(CraftingRecipe recipe, string key, bool cash = false)
        {
            var materials = cash ? "" : await Materials(recipe);
            var wire = $"ExchangeItem?exchangeID={recipe.ExchangeId}&exchangeCnt=1&materialGroupID=1" +
                $"&isUsingCash={(cash ? 1 : 0)}&data={materials}&cKey={key}";
            return (await Send(http, session, wire))["desc"]!;
        }

        var first = await Exchange(daily, "daily");
        var count = first["exchangeInfo"]!["exchangeLimit"]![0]!;
        Assert.Equal(1, (int)count["count"]!);
        Assert.Equal(EmblemService.NextReset(clock.Now.ToUnixTimeSeconds()), (long)count["limitTime"]!);
        var failed = await Exchange(fail, "failed");
        Assert.Equal(0, (int)failed["history"]![0]!["resultType"]!);
        Assert.DoesNotContain(failed["exchangeInfo"]!["exchangeLimit"]!.AsArray(), x => (int)x!["gID"]! == fail.ExchangeId);
        var crystalRecipe = data.Recipes[1000001];
        var byMaterial = await Exchange(crystalRecipe, "before-crystals");
        Assert.Equal(1, (int)byMaterial["exchangeInfo"]!["exchangeLimit"]!.AsArray()
            .Single(x => (int)x!["gID"]! == crystalRecipe.ExchangeId)!["count"]!);
        var paid = await Exchange(crystalRecipe, "crystals", cash: true);
        Assert.Equal(Gold(byMaterial), Gold(paid));
        Assert.Equal(crystalRecipe.CostCash, Cash(byMaterial) - Cash(paid));
        Assert.Equal(2, (int)paid["exchangeInfo"]!["exchangeLimit"]!.AsArray()
            .Single(x => (int)x!["gID"]! == crystalRecipe.ExchangeId)!["count"]!);
        Assert.DoesNotContain(paid["updateItemList"]!.AsArray(), x => crystalRecipe.Materials[1]
            .SelectMany(m => m.ItemIds).Contains((int)x!["id"]!));
        clock.Now = clock.Now.AddHours(2);
        var after = (await Send(http, session, "ExchangeInfo"))["desc"]!["exchangeLimit"]!.AsArray();
        Assert.DoesNotContain(after, x => (int)x!["gID"]! == daily.ExchangeId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ConverterHeroSelectorGrantsUpgradesAndConvertsDuplicates(int startingTier)
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start(draw: _ => 0);
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var crafting = server.Services.GetRequiredService<CraftingContent>();
        var definitions = server.Services.GetRequiredService<ItemIndexContent>().Items.ToDictionary(x => x.ItemId);
        var heroes = server.Services.GetRequiredService<HigherGrowthContent>();
        var growth = server.Services.GetRequiredService<HeroGrowthContent>();
        var equipment = server.Services.GetRequiredService<EquipmentContent>();
        var recipe = crafting.Recipes[10006003];
        var group = startingTier == 0 ? 89 : 1;
        var candidate = crafting.HeroChoices[recipe.RewardValue].Single(x => heroes.Heroes[x.Key].Group == group);
        var form = heroes.Heroes[candidate.Key];
        var slots = recipe.Materials[1];
        string? existingRoll = null;
        var ids = (await accounts.ExecuteAsync(session.Binding, (account, _) =>
        {
            var starter = growth.Summons[form.Group].Hero.DeepClone().AsObject();
            var previous = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == form.Group);
            if (startingTier == 1)
            {
                var firstGear = starter["equipments"]![0]!;
                var firstRank = equipment.Equipment.Values.Single(x => x.Group == group && x.Slot == 1 && x.Rank == 6);
                var rule = equipment.Options[firstRank.OptionGroup].First(x => x.Weight > 0);
                existingRoll = $"{firstRank.OptionGroup}-{rule.Type}-{rule.Maximum}";
                firstGear["id"] = firstRank.Id;
                firstGear["opt"] = existingRoll;
                firstGear["ep"] = 30;
                firstGear["customField"] = 17;

                var secondRank = equipment.Equipment.Values.Single(x => x.Group == group && x.Slot == 2 && x.Rank == 20);
                starter["equipments"]![1]!["id"] = secondRank.Id;
                starter["skill"]![0] = (int)starter["skill"]![0]! / 100 * 100 + 3;
            }
            if (startingTier != 0)
            {
                var hero = new AccountCharacter
                {
                    AccountId = account.Id, CharacterId = startingTier == 2 ? form.Id : (long)starter["id"]!,
                    Level = 23, Experience = 32, DetailsJson = starter.ToJsonString(),
                };
                if (previous is null) account.Characters.Add(hero);
                else HeroIdentityChanges.Replace(account, previous, hero);
            }
            else Assert.Null(previous);
            return slots.Select(x => Grant(account, definitions[x.ItemIds.Single()], x.Quantity)).ToArray();
        }))!;
        var wire = $"ExchangeItem?exchangeID={recipe.ExchangeId}&exchangeCnt=1&materialGroupID=1&isUsingCash=0&cKey=hero&data=" +
            Encode(string.Join(',', slots.Select((x, i) => $"{ids[i]}-{x.Slot}-{x.Quantity}")));
        var receipt = await Send(http, session, wire);
        Assert.Equal(1, (int)receipt["desc"]!["isSendMail"]!);
        var listed = await Send(http, session, "GetMailList");
        var number = (long)listed["desc"]!["mailList"]![0]!["no"]!;
        var request = $"AcquireMailItem?mailNo={number}&chosenType=0&pickItemID={candidate.Key}&cKey=hero-choice";
        var claim = await Send(http, session, request);
        var next = await accounts.OpenSelectedGameSessionAsync();
        Assert.True(JsonNode.DeepEquals(claim, await Send(http, next, request)));
        var result = claim["desc"]!;
        if (startingTier == 2)
        {
            Assert.Null(result["newHeroList"]);
            Assert.Equal(candidate.Value.Refund, (int)result["attachList"]![0]!["qty"]!);
            Assert.Equal(candidate.Value.Fragment, (int)result["updateItemList"]![0]!["id"]!);
        }
        else
        {
            var hero = Assert.Single(result["newHeroList"]!.AsArray())!;
            Assert.Equal(candidate.Key, (int)hero["id"]!);
            Assert.Equal(60, (int)hero["lv"]!);
            Assert.Equal(60, (int)hero["mLv"]!);
            Assert.Equal(6, (int)hero["grade"]!);
            Assert.Equal(6, (int)hero["aLv"]!);
            foreach (var field in new[] { "exp", "pg", "psp", "rpup" })
                Assert.Equal(0, (int)hero[field]!);
            Assert.Equal(startingTier == 0 ? form.Skills[0] % 100 : 3, (int)hero["skill"]![0]! % 100);

            var gear = hero["equipments"]!.AsArray();
            Assert.Equal(4, gear.Count);
            foreach (var row in gear)
            {
                var item = equipment.Equipment[(int)row!["id"]!];
                Assert.Equal(20, item.Rank);
                var optionGroups = equipment.Equipment.Values
                    .Where(x => x.Group == group && x.Slot == item.Slot && x.Rank <= item.Rank && x.OptionGroup > 0)
                    .OrderBy(x => x.Rank).Select(x => x.OptionGroup).ToArray();
                var rolls = ((string)row["opt"]!).Split(',').Select(roll => roll.Split('-').Select(int.Parse).ToArray()).ToArray();
                Assert.Equal(optionGroups, rolls.Select(roll => roll[0]));
                Assert.Single(rolls.Select(roll => roll[1]).Distinct());
                foreach (var roll in rolls)
                {
                    var rule = equipment.Options[roll[0]].Single(x => x.Type == roll[1]);
                    Assert.InRange(roll[2], rule.Minimum, rule.Maximum);
                }
            }
            if (startingTier == 1)
            {
                Assert.Contains(existingRoll!, ((string)gear[0]!["opt"]!).Split(','));
                Assert.Equal(0, (int)gear[0]!["ep"]!);
                Assert.Equal(17, (int)gear[0]!["customField"]!);
            }
            var saved = Assert.Single((await Read(accounts, next)).Characters, x => x.CharacterId == form.Id);
            Assert.True(JsonNode.DeepEquals(hero, HeroGrowthService.Snapshot(saved)));
        }
        Assert.Equal(0, (int)result["unreadMailCount"]!);
        Assert.Single((await Read(accounts, next)).Characters, x => x.CharacterId == form.Id);
    }

    private static long Grant(Account account, ItemDefinition item, int quantity) =>
        InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack, quantity)[0].InstanceId;

    private static long Gold(JsonNode desc) => (long)desc["ugi"]!["gcoin"]!;
    private static long Cash(JsonNode desc) => (long)desc["ugi"]!["gcashFree"]! + (long)desc["ugi"]!["gcashPay"]!;
}
