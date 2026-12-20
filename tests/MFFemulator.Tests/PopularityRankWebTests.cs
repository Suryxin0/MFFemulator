using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task PopularityUsesQualifiedGrowthAndRecentNonGoldMythicTransactions()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(14);
        try
        {
            GameSession player;
            int group, costume;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var higher = server.Services.GetRequiredService<HigherGrowthContent>();
                var basic = server.Services.GetRequiredService<HeroGrowthContent>();
                var closure = server.Services.GetRequiredService<HeroClosureContent>();
                group = basic.Summons.First(row => row.Value.NativeTier == 2).Key;
                var form = higher.Heroes.Values.First(row => row.Group == group && row.Tier == 2 && row.Grade == 6 && row.Uniform == 0);
                var fragment = higher.Fragments.First().Key;
                var fragmentExp = closure.NativeFragmentExperience[form.Id];
                var threshold = higher.Thresholds[$"{form.Status}:{form.Grade}:59"];
                var count = (threshold + fragmentExp - 1) / fragmentExp;
                long serial = 0;
                var offers = server.Services.GetRequiredService<UniformShopContent>();
                var uniforms = server.Services.GetRequiredService<UniformContent>();
                var gold = offers.Goods.Values.First(row => row.PriceType == 2);
                var sold = offers.Goods.Values.First(row => row.PriceType != 2 &&
                    offers.Goods.Values.All(other => other.Group != row.Group || other.PriceType != 2) &&
                    uniforms.At(row.Group, 6) is not null);
                costume = uniforms.At(sold.Group, 1)!.Item;
                var mythic = uniforms.At(sold.Group, 6)!.Item;
                player = await Open(admin, "Growth popularity fixture");
                var store = server.Services.GetRequiredService<IGameMasterStore>();
                await store.ExecuteManagementAsync(player.Binding.AccountId, "fixture", (account, _) =>
                {
                    account.Characters.Add(new() { CharacterId = form.Id, Level = 59,
                        DetailsJson = new JsonObject { ["gid"] = group, ["pg"] = 0, ["mLv"] = 60, ["equipments"] = new JsonArray() }.ToJsonString() });
                    serial = account.Items.Max(item => item.InstanceId) + 1;
                    account.Items.Add(new() { InstanceId = serial, ItemId = fragment, ItemType = 100,
                        Quantity = count, DetailsJson = "{}" });
                    return new GameMasterMutation<bool>(true, "");
                });

                const string recent = "UsedHeroRank?rankType=1&value1=2&value2=0&version=0";
                const string overall = "UsedHeroRank?rankType=2&value1=2&value2=0&version=0";
                Assert.Empty(PopularIds(await FriendSend(client, player, recent)));
                Assert.DoesNotContain(group, PopularIds(await FriendSend(client, player, overall)));
                Assert.Null(await admin.ExecuteAsync<object>(player.Binding, (account, _) =>
                {
                    account.Characters.Single(row => row.CharacterId == form.Id).Level = 60;
                    return null;
                }));
                Assert.DoesNotContain(group, PopularIds(await FriendSend(client, player, overall)));
                var data = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes($"{serial}-{count}")));
                var level = $"T2UseHeroMap?heroGroupID={group}&cnt={count}&data={data}&cKey=rank-native-level";
                var leveled = await FriendSend(client, player, level);
                Assert.Equal(60, (int)leveled["hero"]![0]!["lv"]!);
                Assert.True(JsonNode.DeepEquals(leveled, await FriendSend(client, player, level)));
                Assert.Contains(group, PopularIds(await FriendSend(client, player, overall)));
                Assert.Empty(PopularIds(await FriendSend(client, player, recent)));

                var committed = clock.Now.ToUnixTimeSeconds();
                await using var db = await server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>().CreateDbContextAsync();
                AddReceipt(PopularityRanking.PurchaseReceipt + "non-gold", new() { ["goodsID"] = sold.Id, ["newCostume"] = new JsonArray(new JsonObject()) });
                AddReceipt(PopularityRanking.PurchaseReceipt + "gold", new() { ["goodsID"] = gold.Id, ["newCostume"] = new JsonArray(new JsonObject()) });
                AddReceipt(PopularityRanking.UpgradeReceipt + "mythic", new() { ["cosGrade"] = 6, ["cosID"] = mythic });
                AddReceipt(PopularityRanking.UniformItemReceipt + "below-mythic", new() { ["cosGrade"] = 5, ["cosID"] = mythic });
                AddReceipt(PopularityRanking.UniformItemReceipt + "xp", new() { ["cos"] = new JsonObject { ["cosGrade"] = 6, ["cosID"] = mythic } });
                await db.SaveChangesAsync();
                clock.Now = clock.Now.AddSeconds(4);
                Assert.Equal(new[] { group }, PopularIds(await FriendSend(client, player, recent)));
                Assert.Equal(new[] { costume }, PopularIds(await FriendSend(client, player, "GetCostumeRank?rankType=6&version=0")));
                Assert.Equal(new[] { costume }, PopularIds(await FriendSend(client, player, "GetCostumeRank?rankType=7&version=0")));

                void AddReceipt(string key, JsonObject desc) => db.HeroGrowthReceipts.Add(new()
                {
                    AccountId = player.Binding.AccountId, Generation = player.Binding.Generation, RequestKey = key,
                    ValueJson = new JsonObject { ["now"] = committed, ["err"] = 0, ["desc"] = desc }.ToJsonString()
                });
            }
            await using var restart = new WarServer(directory, clock: clock);
            using var resumed = restart.CreateClient();
            Assert.Equal(new[] { group }, PopularIds(await FriendSend(resumed, player, "UsedHeroRank?rankType=1&value1=2&value2=0&version=0")));
            Assert.Equal(new[] { costume }, PopularIds(await FriendSend(resumed, player, "GetCostumeRank?rankType=7&version=0")));
            clock.Now = clock.Now.AddDays(14);
            Assert.Empty(PopularIds(await FriendSend(resumed, player, "UsedHeroRank?rankType=1&value1=2&value2=0&version=0")));
            Assert.Empty(PopularIds(await FriendSend(resumed, player, "GetCostumeRank?rankType=6&version=0")));
            Assert.Contains(group, PopularIds(await FriendSend(resumed, player, "UsedHeroRank?rankType=2&value1=2&value2=0&version=0")));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task PopularityReadsEquippedCardsGearAndActiveIso8Bonuses()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(14);
        try
        {
            await using var server = new WarServer(directory, clock: clock);
            using var client = server.CreateClient();
            var applicant = await Open(server.Services.GetRequiredService<AccountAdministration>(), "Popularity loadouts fixture");
            var content = server.Services.GetRequiredService<ComicCardContent>();
            var gear = server.Services.GetRequiredService<SpecialEquipmentContent>();
            var items = server.Services.GetRequiredService<ItemIndexContent>();
            var higher = server.Services.GetRequiredService<HigherGrowthContent>();
            var premiumGroups = content.Items.Values.Where(row => row.Grade > content.MaxGrade).Select(row => row.Group).ToHashSet();
            var normal = content.Items.Values.First(row => !premiumGroups.Contains(row.Group));
            var premium = content.Items.Values.First(row => row.Grade > content.MaxGrade);
            var ctp = gear.Items.Values.First(row => row.Grade > 6 && row.Group != gear.OrdinaryGroup &&
                gear.Items.Values.Any(other => other.Group == row.Group && other.Grade == 6));
            var baseCtp = gear.Items.Values.Single(row => row.Group == ctp.Group && row.Grade == 6);
            var store = server.Services.GetRequiredService<IGameMasterStore>();
            var group = await store.ExecuteManagementAsync(applicant.Binding.AccountId, "fixture", (account, _) =>
            {
                var hero = account.Characters.First(row => higher.Heroes.ContainsKey(row.CharacterId));
                var heroGroup = higher.Heroes[hero.CharacterId].Group;
                var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
                details["equipments"]!.AsArray().Add(new JsonObject { ["gid"] = heroGroup, ["type"] = 7, ["id"] = ctp.Id });
                var serial = account.Items.Max(item => item.InstanceId) + 1;
                long Mount(int type, int id)
                {
                    account.Items.Add(new() { InstanceId = serial, ItemType = type, ItemId = id, Quantity = 1, DetailsJson = "{\"wear\":1}" });
                    return serial++;
                }
                var profile = account.Progress.Single(row => row.Name == "accountInfo");
                var accountInfo = JsonNode.Parse(profile.ValueJson)!.AsObject();
                accountInfo["cardDeck"] = new JsonObject
                {
                    ["1"] = new JsonArray(Mount(106, normal.Id), Mount(106, premium.Id), 0, 0, 0)
                };
                profile.ValueJson = accountInfo.ToJsonString();
                details["curIsoDeckNo"] = 1;
                details["isoDeckList"] = new JsonArray(new JsonObject
                {
                    ["no"] = 1, ["setID"] = 42, ["slots"] = string.Join(',', new[] { 200, 201, 202, 203, 205, 204, 207, 207 }
                        .Select(type => Mount(type, items.Items.First(item => item.ItemType == type).ItemId)))
                });
                hero.DetailsJson = details.ToJsonString();
                return new GameMasterMutation<int>(heroGroup, "");
            });

            Assert.Equal(new[] { normal.Group }, PopularIds(await FriendSend(client, applicant, "UsedHeroRank?rankType=8&value1=1&value2=0&version=0")));
            Assert.Equal(new[] { premium.Group }, PopularIds(await FriendSend(client, applicant, "UsedHeroRank?rankType=8&value1=2&value2=0&version=0")));
            Assert.Equal(new[] { baseCtp.Id }, PopularIds(await FriendSend(client, applicant, $"UsedHeroRank?rankType=9&value1={group}&value2=0&version=0")));
            Assert.Equal(new[] { 42 }, PopularIds(await FriendSend(client, applicant, $"UsedHeroRank?rankType=10&value1={group}&value2=0&version=0")));
            await Open(server.Services.GetRequiredService<AccountAdministration>(), "Popularity ranking viewer");
            var viewer = await server.Services.GetRequiredService<AccountAdministration>().OpenSelectedGameSessionAsync();
            await server.Services.GetRequiredService<AccountAdministration>().ResetAsync(applicant.Binding.AccountId);
            Assert.DoesNotContain(baseCtp.Id, PopularIds(await FriendSend(client, viewer, $"UsedHeroRank?rankType=9&value1={group}&value2=0&version=0")));
            Assert.True(PopularIds(await FriendSend(client, viewer, $"UsedHeroRank?rankType=10&value1={group}&value2=0&version=0")).Length > 1);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static int[] PopularIds(JsonObject result) => result["ranks"]!.AsArray().Select(row => (int)row!["id"]!).ToArray();
}
