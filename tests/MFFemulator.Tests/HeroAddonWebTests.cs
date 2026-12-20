using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task EliteGearUsesCurrentPricesAndPersistsLevelBreakthroughAndAllocations()
    {
        const int group = 1;
        const long startingGold = 100_000_000;
        var directory = TemporaryDirectory();
        var roll = 0;
        try
        {
            string token, key;
            JsonObject skillReset;
            long gold = startingGold;
            await using (var server = new WarServer(directory, draw: _ => roll))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var content = server.Services.GetRequiredService<HeroAddonContent>();
                var materials = content.Levels.Values.SelectMany(level => level.Price.Materials)
                    .Concat(content.Groups[group].Price.Materials).DistinctBy(row => row.Id)
                    .Select(row => row with { Quantity = 100_000 });
                await SeedGear(server, group, startingGold, materials,
                    new JsonObject { ["level"] = 0, ["legacyNote"] = "preserve" });

                const string open = "OpenHeroAddon?heroGroupID=1&cKey=elite-open";
                var opened = await Send(client, token, key, open);
                var gear = opened["hero"]!["addon"]!;
                Assert.Equal(1, (int)gear["level"]!);
                Assert.Equal("preserve", (string?)gear["legacyNote"]);
                Assert.Equal(gold -= content.Groups[group].Price.Coin, (long)opened["ugi"]!["gcoin"]!);
                foreach (var material in content.Groups[group].Price.Materials)
                    Assert.Equal(100_000 - material.Quantity,
                        (long)Assert.Single(opened["updateItemList"]!.AsArray(), row => (int?)row?["id"] == material.Id)!["qty"]!);
                Assert.True(JsonNode.DeepEquals(opened, await Send(client, token, key, open)));

                static string Points(int id) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes($"{id}-1")));
                var stat = content.Stats.Keys.First();
                var statResult = await Send(client, token, key,
                    $"SelectAddonStat?heroGroupID=1&selectStat={Points(stat)}&cKey=stat");
                Assert.Equal(1, Allocated(statResult, "addonStat"));
                var statReset = await Send(client, token, key, "ResetAddonPoint?heroGroupID=1&resetType=1&cKey=stat-reset");
                Assert.Equal(0, Allocated(statReset, "addonStat"));
                Assert.Equal(gold -= content.StatResetPrice, (long)statReset["ugi"]!["gcoin"]!);

                var levelEleven = await Send(client, token, key, "EnchantHeroAddon?heroGroupID=1&targetLevel=11&cKey=elite-level11");
                Assert.Equal(11, (int)levelEleven["hero"]!["addon"]!["level"]!);
                Assert.Equal(gold -= Enumerable.Range(2, 10).Sum(level => content.Levels[level].Price.Coin),
                    (long)levelEleven["ugi"]!["gcoin"]!);
                var beforeBulk = await Send(client, token, key, "Login?");
                var beforeStacks = beforeBulk["inventory"]!.AsArray().ToDictionary(item => (long)item!["isn"]!);
                var bulk = await Send(client, token, key, "EnchantHeroAddon?heroGroupID=1&targetLevel=38&cKey=elite-level38");
                Assert.Equal(38, (int)bulk["hero"]!["addon"]!["level"]!);
                Assert.Equal(gold -= 1_530_000, (long)bulk["ugi"]!["gcoin"]!);
                var spent = bulk["updateItemList"]!.AsArray().ToDictionary(item => (int)item!["id"]!,
                    item => (long)beforeStacks[(long)item!["isn"]!]!["qty"]! - (long)item["qty"]!);
                Assert.Equal(5, spent.Count);
                Assert.Equal(1798, spent[10199001]);
                Assert.Equal(318, spent[10199003]);
                Assert.Equal(1026, spent[9831]);
                Assert.Equal(5714, spent[10199002]);
                Assert.Equal(592, spent[10199004]);

                var trained = await Send(client, token, key, "EnchantHeroAddon?heroGroupID=1&targetLevel=40&cKey=elite-level40");
                Assert.Equal(40, (int)trained["hero"]!["addon"]!["level"]!);
                Assert.Equal(gold -= content.Levels[39].Price.Coin + content.Levels[40].Price.Coin,
                    (long)trained["ugi"]!["gcoin"]!);
                var first = await Send(client, token, key, "RankUpHeroAddon?heroGroupID=1&isAuto=0&cKey=elite-try");
                Assert.Equal(1, (int)first["successType"]!);
                Assert.Equal(25_000, (int)first["addPoint"]!);
                Assert.Equal(25_000, (int)first["hero"]!["addon"]!["enchantPoint"]!);
                Assert.Equal(gold -= content.Levels[41].Price.Coin, (long)first["ugi"]!["gcoin"]!);
                roll = content.PointLimit - 1;
                var win = await Send(client, token, key, "RankUpHeroAddon?heroGroupID=1&isAuto=0&cKey=elite-win");
                Assert.Equal(3, (int)win["successType"]!);
                Assert.Equal(41, (int)win["hero"]!["addon"]!["level"]!);
                Assert.Equal(0, (int)win["hero"]!["addon"]!["enchantPoint"]!);
                Assert.Equal(gold -= content.Levels[41].Price.Coin, (long)win["ugi"]!["gcoin"]!);

                var skill = content.SkillGroups[content.Groups[group].SkillGroup][0];
                Assert.Equal(6, content.SkillCaps[skill]);
                var skillResult = await Send(client, token, key,
                    $"SelectAddonSkill?heroGroupID=1&selectSkill={Points(skill)}&cKey=skill");
                Assert.Equal(1, Allocated(skillResult, "addonSkill"));
                skillReset = await Send(client, token, key, "ResetAddonPoint?heroGroupID=1&resetType=2&cKey=skill-reset");
                Assert.Equal(0, Allocated(skillReset, "addonSkill"));
                Assert.Equal(gold -= content.SkillResetPrice, (long)skillReset["ugi"]!["gcoin"]!);
            }

            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                var current = await Send(client, token, key, "Login?");
                var hero = Assert.Single(current["heroList"]!.AsArray(), row => (int?)row?["gid"] == group);
                Assert.True(JsonNode.DeepEquals(skillReset["hero"]!["addon"], hero!["addon"]));
                Assert.Equal(gold, (long)current["ugi"]!["gcoin"]!);
                Assert.True(JsonNode.DeepEquals(skillReset,
                    await Send(client, token, key, "ResetAddonPoint?heroGroupID=1&resetType=2&cKey=skill-reset")));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("gold")]
    [InlineData("material")]
    [InlineData("next level")]
    public async Task EliteGearAutomaticBreakthroughChargesOnlyAttemptsActuallyMade(string stop)
    {
        const int group = 1;
        var directory = TemporaryDirectory();
        var tries = 0;
        var reachesNextLevel = stop == "next level";
        try
        {
            await using var server = new WarServer(directory, draw: maximum =>
                ++tries == 2 && reachesNextLevel ? maximum - 1 : 0);
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var rule = server.Services.GetRequiredService<HeroAddonContent>().Levels[41];
            var startingGold = rule.Price.Coin * (stop == "gold" ? 2 : 4);
            var materialSteps = stop == "material" ? 2 : 4;
            await SeedGear(server, group, startingGold, rule.Price.Materials
                .Select(row => row with { Quantity = row.Quantity * materialSteps }),
                new JsonObject { ["level"] = 40, ["enchantPoint"] = 0 });
            const string request = "RankUpHeroAddon?heroGroupID=1&isAuto=1&cKey=elite-auto";
            var result = await Send(client, token, key, request);
            Assert.Equal(2, (int)result["totalTryCount"]!);
            Assert.Equal(reachesNextLevel ? 1_025_000 : 50_000, (int)result["totalAddPoint"]!);
            Assert.Equal(startingGold - 2 * rule.Price.Coin, (long)result["ugi"]!["gcoin"]!);
            Assert.Equal(reachesNextLevel ? 41 : 40, (int)result["hero"]!["addon"]!["level"]!);
            Assert.Equal(reachesNextLevel ? 0 : 50_000, (int)result["hero"]!["addon"]!["enchantPoint"]!);
            foreach (var cost in rule.Price.Materials)
                Assert.Equal((materialSteps - 2) * cost.Quantity,
                    (long)Assert.Single(result["updateItemList"]!.AsArray(), row => (int?)row?["id"] == cost.Id)!["qty"]!);
            Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, request)));
            Assert.Equal(2, tries);
            var login = await Send(client, token, key, "Login?");
            var hero = Assert.Single(login["heroList"]!.AsArray(), row => (int?)row?["gid"] == group);
            Assert.True(JsonNode.DeepEquals(result["hero"]!["addon"], hero!["addon"]));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static async Task SeedGear(WarServer server, int group, long gold, IEnumerable<EquipmentMaterial> materials,
        JsonObject addon)
    {
        var startingForm = server.Services.GetRequiredService<HeroGrowthContent>().Summons[group].Hero;
        var form = server.Services.GetRequiredService<HigherGrowthContent>().Heroes.Values.Single(
            row => row.Group == group && row.Tier == 4 && row.Grade == 6 && row.Uniform == 0);
        await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "elite-gear-fixture", (account, _) =>
        {
            var previous = account.Characters.SingleOrDefault(row => (int?)JsonNode.Parse(row.DetailsJson)?["gid"] == group);
            if (previous is not null) account.Characters.Remove(previous);
            var details = startingForm.DeepClone().AsObject();
            foreach (var field in new[] { "id", "lv", "exp" }) details.Remove(field);
            details["grade"] = 6;
            details["aLv"] = 6;
            details["mLv"] = 80;
            details["addon"] = addon.DeepClone();
            account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id,
                Level = 80, DetailsJson = details.ToJsonString() });
            account.Balances.Single(row => row.Resource == "gcoin").Amount = gold;
            long serial = 9000;
            foreach (var material in materials)
            {
                foreach (var item in account.Items.Where(row => row.ItemId == material.Id).ToArray())
                    account.Items.Remove(item);
                account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = ++serial,
                    ItemId = material.Id, ItemType = material.Type, Quantity = material.Quantity, DetailsJson = "{}" });
            }
            return new GameMasterMutation<bool>(true, "");
        });
    }

    private static int Allocated(JsonObject reply, string points) =>
        reply["hero"]!["addon"]![points]!.AsArray().Sum(row => (int)row!["lv"]!);
}
