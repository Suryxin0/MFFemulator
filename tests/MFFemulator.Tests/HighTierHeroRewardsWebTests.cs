using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class ShopWebTests
{
    [Theory]
    [InlineData(3, true, false)]
    [InlineData(3, false, true)]
    [InlineData(4, true, false)]
    [InlineData(4, false, true)]
    public async Task NewHighTierSelectorsGrantAndRefundWithoutRewritingExistingGrowth(int tier, bool awakened, bool upgrade)
    {
        var path = TestDirectory();
        var clock = new ShopClock();
        GameSession session;
        int choice;
        int group;
        int fragment;
        int refund;
        long agentBefore;
        string request;
        JsonObject granted;
        try
        {
            await using (var server = new Host(path, clock))
            using (var client = server.CreateClient())
            {
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                var id = await accounts.CreateAsync("High-tier selector");
                await accounts.SelectAsync(id);
                session = await accounts.OpenSelectedGameSessionAsync();
                var items = server.Services.GetRequiredService<ItemIndexContent>();
                var catalog = server.Services.GetRequiredService<MailboxContent>();
                var higher = server.Services.GetRequiredService<HigherGrowthContent>();
                var growth = server.Services.GetRequiredService<HeroGrowthContent>();
                var equipment = server.Services.GetRequiredService<EquipmentContent>();
                var cap = server.Services.GetRequiredService<HeroClosureContent>().AwakeSkillCap;
                var uniform = server.Services.GetRequiredService<UniformContent>();
                var original = (await accounts.LoadGameAccountAsync(session.Binding))!;
                var initialGroups = original.Characters.Select(hero => higher.Heroes[hero.CharacterId].Group).ToHashSet();
                var baseline = tier == 3 ? 6 : 12;
                var uniforms = higher.Heroes.Values.Where(form =>
                        form.Tier == tier && form.Grade == 6 && form.Uniform > 0 && uniform.At(form.Uniform, 1) is not null)
                    .ToLookup(form => form.Group);
                var (pool, selected) = catalog.HeroSelectors
                    .SelectMany(entry => entry.Value.Where(row =>
                        row.Value.Potential == baseline && !initialGroups.Contains(higher.Heroes[row.Key].Group) &&
                        (higher.Heroes[row.Key].Skills[8] > 0) == awakened &&
                        (!upgrade || uniforms.Contains(higher.Heroes[row.Key].Group)) &&
                        (tier != 3 || !higher.Potentials.ContainsKey($"{higher.Heroes[row.Key].Group}:7")))
                        .Select(row => (entry.Key, row)))
                    .First();
                choice = selected.Key;
                group = higher.Heroes[choice].Group;
                fragment = selected.Value.Fragment;
                refund = selected.Value.Refund;
                Assert.Equal(tier == 3 ? 512 : 640, refund);
                var item = items.Items.First(row => row.ItemType == 307 && row.UseValue == pool);
                agentBefore = (long)HeroAgentGrowth.Snapshot(original, growth)["agge"]!;
                var target = upgrade ? uniforms[group].First() : higher.Heroes[choice];
                var costume = upgrade ? uniform.At(target.Uniform, 1)!.Item : 0;
                if (upgrade)
                {
                    await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                    {
                        var source = higher.Heroes.Values.First(form => form is { Tier: 2, Grade: 6 } &&
                            form.Group == group && form.Uniform == target.Uniform);
                        AddFixtureHero(account, growth.Summons[group].Hero, source, level: 70, mastery: 6, potential: 6);
                        var hero = account.Characters.Single(row => row.CharacterId == source.Id);
                        var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
                        details["psp"] = 712;
                        details["cosID"] = costume;
                        details["unknownFixtureField"] = new JsonObject { ["retained"] = 22 };
                        hero.DetailsJson = details.ToJsonString();
                        var profile = account.Progress.Single(row => row.Name == "accountInfo");
                        var value = JsonNode.Parse(profile.ValueJson)!.AsObject();
                        value["repHeroId"] = source.Id;
                        value["heroID"] = new JsonArray(source.Id);
                        profile.ValueJson = value.ToJsonString();
                        return new JsonObject();
                    });
                }
                var gm = server.Services.GetRequiredService<GameMasterDelivery>();
                Assert.Equal(GrantRoute.Selector, await gm.GrantAsync(id, session.Binding.Generation, item.ItemId, 2));
                var boxes = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
                var mailNos = boxes.Where(row => (int?)row?["aID"] == pool).Select(row => (long)row!["no"]!).ToArray();
                Assert.Equal(2, mailNos.Length);
                request = $"AcquireMailItem?mailNo={mailNos[0]}&chosenType=0&pickItemID={choice}&cKey=new-high-tier";
                granted = await Send(client, session, request);
                var heroRow = Assert.Single(granted["desc"]!["newHeroList"]!.AsArray())!.AsObject();
                Assert.Equal(target.Id, (long)heroRow["id"]!);
                Assert.Equal(costume, (int)heroRow["cosID"]!);
                Assert.Equal(tier == 3 ? 70 : 80, (int)heroRow["lv"]!);
                Assert.Equal(heroRow["lv"]!.GetValue<int>(), heroRow["mLv"]!.GetValue<int>());
                Assert.Equal(baseline, (int)heroRow["pg"]!);
                Assert.Equal(6, (int)heroRow["aLv"]!);
                Assert.Equal(upgrade && tier == 3 ? 712 : 0, (int)heroRow["psp"]!);
                Assert.All(heroRow["equipments"]!.AsArray(), gear => Assert.Equal(tier == 3 ? 25 : 30,
                    equipment.Equipment[(int)gear!["id"]!].Rank));
                var skills = heroRow["skill"]!.AsArray();
                Assert.Equal(awakened ? 7 : 6, skills.Count);
                if (awakened) Assert.Equal(target.Skills[8] / 100 * 100 + cap, (int)skills[6]!);
                if (tier == 4) Assert.All(new[] { 0, 1, 2, 4, 5 }, i => Assert.Equal(10, (int)skills[i]! % 100));
                if (upgrade)
                {
                    Assert.Equal(22, (int)heroRow["unknownFixtureField"]!["retained"]!);
                    Assert.Equal(target.Id, (long)granted["desc"]!["repHeroId"]!);
                    var updated = (await accounts.LoadGameAccountAsync(session.Binding))!;
                    var profile = JsonNode.Parse(updated.Progress.Single(row => row.Name == "accountInfo").ValueJson);
                    Assert.Equal(target.Id, (long)profile!["heroID"]![0]!);
                }
                var agentDelta = growth.AgentGrowth[$"{tier}:6"] - (upgrade ? growth.AgentGrowth["2:6"] : 0);
                Assert.Equal(agentBefore + agentDelta, (long)granted["desc"]!["aro"]!["agge"]!);
                var duplicate = (await Send(client, session,
                    $"AcquireMailItem?mailNo={mailNos[1]}&chosenType=0&pickItemID={choice}&cKey=duplicate-high-tier"))["desc"]!;
                Assert.Null(duplicate["newHeroList"]);
                var award = Assert.Single(duplicate["attachList"]!.AsArray())!;
                Assert.Equal(100, (int)award["type"]!);
                Assert.Equal(fragment, (int)award["value"]!);
                Assert.Equal(refund, (int)award["qty"]!);
                Assert.Equal(refund, duplicate["updateItemList"]!.AsArray().Single(row => (int?)row?["id"] == fragment)!["qty"]!.GetValue<int>() -
                    original.Items.Where(row => row.ItemId == fragment).Sum(row => row.Quantity));
            }

            await using var restarted = new Host(path, clock);
            using var restored = restarted.CreateClient();
            var saved = (await restarted.Services.GetRequiredService<AccountAdministration>().LoadGameAccountAsync(session.Binding))!;
            var loaded = Assert.Single(saved.Characters, row => (int?)JsonNode.Parse(row.DetailsJson)?["gid"] == group);
            Assert.True(JsonNode.DeepEquals(granted["desc"]!["newHeroList"]![0], HeroGrowthService.Snapshot(loaded)));
            Assert.True(JsonNode.DeepEquals(granted, await Send(restored, session, request)));
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task NativeTierThreeProductUsesStartingHeroAndSameVersionDuplicateRefund()
    {
        const int item = 10175;
        const int heroId = 1024101;
        var path = TestDirectory();
        try
        {
            await using var server = new Host(path, new ShopClock());
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            var id = await accounts.CreateAsync("Native hero package");
            await accounts.SelectAsync(id);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var gm = server.Services.GetRequiredService<GameMasterDelivery>();
            Assert.Equal(GrantRoute.Package, await gm.GrantAsync(id, session.Binding.Generation, item, 2));
            var growth = server.Services.GetRequiredService<HeroGrowthContent>();
            var seed = growth.Summons[241];
            Assert.Equal(3, seed.NativeTier);
            var first = await Open("first-native-hero");
            Assert.True(JsonNode.DeepEquals(seed.Hero, Assert.Single(first["newHeroList"]!.AsArray())));
            var duplicate = await Open("duplicate-native-hero");
            Assert.Null(duplicate["newHeroList"]);
            var attachment = Assert.Single(duplicate["attachList"]!.AsArray())!;
            Assert.Equal(seed.MaterialId, (int)attachment["value"]!);
            Assert.Equal(8, (int)attachment["qty"]!);

            async Task<JsonNode> Open(string requestKey)
            {
                var mail = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
                var product = mail.First(row => (int?)row?["aType"] == 103 && (int?)row?["aID"] == item)!;
                var unwrapped = await Send(client, session, $"AcquireMailItem?mailNo={product["no"]}&chosenType=2&cKey={requestKey}-product");
                Assert.Equal(item, (int)unwrapped["desc"]!["packageID"]!);
                var rewards = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
                var hero = Assert.Single(rewards, row => (int?)row?["aType"] == 200 && (int?)row?["aID"] == heroId)!;
                return (await Send(client, session, $"AcquireMailItem?mailNo={hero["no"]}&chosenType=0&cKey={requestKey}-hero"))["desc"]!;
            }
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task EighthEpicHeroRewardUsesSameVersionConditionsAndReplaysCurrentStateAfterRestart()
    {
        const int group = 1080;
        const string request = "GetAdditionalHero?group=1080";
        var path = TestDirectory();
        var clock = new ShopClock();
        GameSession session;
        int rewardId;
        try
        {
            await using (var server = new Host(path, clock))
            using (var client = server.CreateClient())
            {
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                var id = await accounts.CreateAsync("Additional Epic hero");
                await accounts.SelectAsync(id);
                session = await accounts.OpenSelectedGameSessionAsync();
                var war = server.Services.GetRequiredService<WarContent>();
                var growth = server.Services.GetRequiredService<HeroGrowthContent>();
                var higher = server.Services.GetRequiredService<HigherGrowthContent>();
                var rules = war.EpicConditionalHeroes[group].ToArray();
                Assert.Equal(8, war.EpicConditionalHeroes.Count);
                Assert.Equal(52, war.EpicConditionalHeroes.Sum(rows => rows.Count()));
                rewardId = rules[0].Reward;
                var reward = higher.Heroes[rewardId];
                await Send(client, session, request, expectedError: 1);
                var original = (await accounts.LoadGameAccountAsync(session.Binding))!;
                var agentBefore = (long)HeroAgentGrowth.Snapshot(original, growth)["agge"]!;
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    foreach (var condition in rules)
                    {
                        var source = higher.Heroes.Values.Single(form => form.Group == condition.HeroGroup &&
                            form.Tier == condition.Tier && form.Grade == condition.Grade && form.Uniform == 0 && form.Visible);
                        AddFixtureHero(account, growth.Summons[source.Group].Hero, source, condition.Level, condition.Mastery, 0);
                    }
                    return new JsonObject();
                });
                var desc = (await Send(client, session, request))["desc"]!.AsObject();
                Assert.Equal("getHero", Assert.Single(desc).Key);
                Assert.True(JsonNode.DeepEquals(growth.Summons[reward.Group].Hero, desc["getHero"]));
                var saved = (await accounts.LoadGameAccountAsync(session.Binding))!;
                Assert.Equal(agentBefore + growth.AgentGrowth[$"{reward.Tier}:1"],
                    (long)HeroAgentGrowth.Snapshot(saved, growth)["agge"]!);
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    account.Characters.Single(row => row.CharacterId == rewardId).Level = 2;
                    return new JsonObject();
                });
            }

            await using var restarted = new Host(path, clock);
            using var restored = restarted.CreateClient();
            var reply = (await Send(restored, session, request))["desc"]!["getHero"]!;
            Assert.Equal(rewardId, (int)reply["id"]!);
            Assert.Equal(2, (int)reply["lv"]!);
        }
        finally { RemoveDirectory(path); }
    }

    private static void AddFixtureHero(Account account, JsonObject seed, HigherHero form, int level, int mastery, int potential)
    {
        var details = seed.DeepClone().AsObject();
        foreach (var field in new[] { "id", "lv", "exp" }) details.Remove(field);
        details["aLv"] = mastery;
        details["pg"] = potential;
        details["grade"] = form.Grade;
        details["mLv"] = Math.Max(level, form.MaximumLevel);
        details["skill"] = new JsonArray(form.Skills.Take(6).Where(id => id != 0)
            .Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        var original = account.Characters.SingleOrDefault(row => (int?)JsonNode.Parse(row.DetailsJson)?["gid"] == form.Group);
        if (original is not null) account.Characters.Remove(original);
        account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id, Level = level,
            Experience = 0, DetailsJson = details.ToJsonString() });
    }
}
