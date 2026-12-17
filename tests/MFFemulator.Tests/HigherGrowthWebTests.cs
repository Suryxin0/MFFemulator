using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed class HigherGrowthWebTests
{
    [Fact]
    public async Task MaterialSkillHttpPersistsAndReplaysAfterHostRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-material-skill-http", Guid.NewGuid().ToString("N"));
        string token, key;
        JsonObject upgraded;
        var request = $"EnhanceSkill?heroID=1000246&heroGroupID=2&skillIDs={B64("100020106-100020110")}&cKey=material-http";
        try
        {
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                await accounts.CreateAsync("Material skill HTTP");
                var session = await accounts.OpenSelectedGameSessionAsync();
                token = session.Binding.Token; key = session.PacketKey;
                var basic = server.Services.GetRequiredService<HeroGrowthContent>();
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    var details = basic.Summons[2].Hero.DeepClone().AsObject();
                    account.Characters.RemoveAll(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 2);
                    foreach (var field in new[] { "id", "lv", "exp" }) details.Remove(field);
                    details["pg"] = 14; details["mLv"] = 82;
                    details["skill"] = new JsonArray(100020106, 100020206, 100020306);
                    account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = 1000246,
                        Level = 80, DetailsJson = details.ToJsonString() });
                    account.Balances.Single(x => x.Resource == "gcoin").Amount = 3000000;
                    account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 1330001,
                        ItemId = 1330001, ItemType = 133, Quantity = 300, DetailsJson = "{\"lockYN\":0}" });
                    return new JsonObject();
                });
                upgraded = await Send(client, request, token, key);
                Assert.Equal(728000, (long)upgraded["desc"]!["coin"]!);
                Assert.Equal(100020110, (int)upgraded["desc"]!["skill"]![0]!);
                Assert.Equal(50, (long)upgraded["desc"]!["item"]![0]!["qty"]!);
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                Assert.True(JsonNode.DeepEquals(upgraded, await Send(client, request, token, key)));
                var login = await Send(client, "Login?", token, key, true);
                var hero = login["desc"]!["heroList"]!.AsArray().Single(x => (long)x!["id"]! == 1000246)!;
                Assert.Equal(100020110, (int)hero["skill"]![0]!);
                Assert.Equal(728000, (long)login["desc"]!["ugi"]!["gcoin"]!);
                var inventory = await Send(client, "SyncData?", token, key);
                var material = inventory["desc"]!["inventory"]!.AsArray().Single(x => (int)x!["id"]! == 1330001)!;
                Assert.Equal(50, (long)material["qty"]!);
            }
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task RenewKeepsMaterialExpEnabledAndThirdPotentialSeedCanLevelHulk()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-third-material-http", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            await accounts.CreateAsync("Third potential HTTP fixture");
            var session = await accounts.OpenSelectedGameSessionAsync();
            var basic = server.Services.GetRequiredService<HeroGrowthContent>();
            await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                var details = basic.Summons[2].Hero.DeepClone().AsObject();
                foreach (var field in new[] { "id", "lv", "exp" }) details.Remove(field);
                details["grade"] = 6; details["pg"] = 14; details["mLv"] = 82;
                account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = 1000246,
                    Level = 80, DetailsJson = details.ToJsonString() });
                account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 9982,
                    ItemId = 9982, ItemType = 353, Quantity = 1000000, DetailsJson = "{\"lockYN\":0}" });
                return new JsonObject();
            });
            var original = (await accounts.LoadGameAccountAsync(session.Binding))!;
            var login = await Send(client, "Login?", session.Binding.Token, session.PacketKey, true);
            var enabled = (int)login["desc"]!["levelupPopupTabOpenYn"]!;
            Assert.Equal(1, enabled);
            foreach (var i in Enumerable.Range(0, 3))
            {
                var renew = await Send(client, $"RenewData?cKey=refresh{i}", session.Binding.Token, session.PacketKey);
                Assert.Equal(enabled, (int)renew["desc"]!["levelupPopupTabOpenYn"]!);
                var seed = Assert.Single(renew["desc"]!["inventory"]!.AsArray(), x => (int)x!["id"]! == 9982)!;
                Assert.Equal(353, (int)seed["type"]!); Assert.Equal(1000000, (long)seed["qty"]!);
            }
            var afterRefresh = (await accounts.LoadGameAccountAsync(session.Binding))!;
            Assert.Equal(original.UpdatedAt, afterRefresh.UpdatedAt);
            Assert.Equal(original.Characters.Select(x => (x.CharacterId, x.Level, x.DetailsJson)).Order(),
                afterRefresh.Characters.Select(x => (x.CharacterId, x.Level, x.DetailsJson)).Order());
            var request = $"PHUseHeroMap?heroGroupID=2&cnt=1000&data={B64("9982-1000")}&cKey=third-level";
            var leveled = await Send(client, request, session.Binding.Token, session.PacketKey);
            Assert.Equal(82, (int)leveled["desc"]!["hero"]![0]!["lv"]!);
            Assert.True(JsonNode.DeepEquals(leveled,
                await Send(client, request, session.Binding.Token, session.PacketKey)));
            var state = (await accounts.LoadGameAccountAsync(session.Binding))!;
            Assert.Equal(999000, state.Items.Single(x => x.ItemId == 9982).Quantity);
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task EncryptedWholeFirstPotentialChainReplaysAfterHostRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-higher-http", Guid.NewGuid().ToString("N"));
        string token, key;
        JsonObject final;
        string finalRequest;
        try
        {
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                await accounts.CreateAsync("Higher HTTP");
                var session = await accounts.OpenSelectedGameSessionAsync(); token = session.Binding.Token; key = session.PacketKey;
                var content = server.Services.GetRequiredService<HigherGrowthContent>();
                var equipment = server.Services.GetRequiredService<EquipmentContent>();
                var basic = server.Services.GetRequiredService<HeroGrowthContent>();
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    var details = basic.Summons[2].Hero.DeepClone().AsObject();
                    foreach (var n in new[] { "id", "lv", "exp" }) details.Remove(n);
                    details["grade"] = 6; details["aLv"] = 6; details["psp"] = 100000;
                    var form = content.Heroes[1000206];
                    details["mLv"] = 60;
                    details["skill"] = new JsonArray(form.Skills.Take(6).Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
                    foreach (var e in details["equipments"]!.AsArray())
                        e!["id"] = equipment.Equipment.Values.Single(x => x.Group == 2 && x.Rank == 25 && x.Slot == (int)e["type"]!).Id;
                    account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id,
                        Level = 60, Experience = 0, DetailsJson = details.ToJsonString() });
                    account.Balances.Single(x => x.Resource == "gcoin").Amount = 100000000;
                    account.Items.Clear();
                    foreach (var item in content.Tiers["2:1"].Materials.Concat(content.Tiers["2:2"].Materials)
                        .Concat(content.Potentials.Values.SelectMany(x => x.Materials.Select(m => new EquipmentMaterial(m.Id, m.Type, 1))))
                        .DistinctBy(x => x.Id))
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = item.Id, ItemId = item.Id,
                            ItemType = item.Type, Quantity = 1000000, DetailsJson = "{\"lockYN\":0}" });
                    return new JsonObject();
                });
                var serials = B64(string.Join(',', content.Tiers["2:1"].Materials.Select(x => x.Id)));
                var t2 = await Send(client, $"UpgradeHeroTier?heroGroupID=2&isn={serials}&cKey=t2", token, key);
                Assert.Equal(1000226, (long)t2["desc"]!["hero"]!["id"]!);
                var opened = await Send(client, "OpenHeroPotential?heroGroupID=2&cKey=open", token, key);
                Assert.Equal(1, (int)opened["desc"]!["hero"]![0]!["pg"]!);
                for (var pg = 1; pg < 6; pg++)
                {
                    var row = content.Potentials[$"2:{pg}"]; var material = row.Materials[0];
                    var qty = (row.SuccessPoints + material.Points - 1) / material.Points;
                    var enhanced = await Send(client, $"UpgradeHeroPotential?heroGroupID=2&cnt={qty}&data={B64($"{material.Id}-{qty}")}&cKey=enhance{pg}", token, key);
                    Assert.Equal(1, (int)enhanced["desc"]!["upgradeRet"]!);
                    var leveled = await Send(client, $"PHUseHeroMap?heroGroupID=2&cnt=10000&data={B64("1000002-10000")}&cKey=level{pg}", token, key);
                    Assert.Equal((int)enhanced["desc"]!["hero"]![0]!["mLv"]!, (int)leveled["desc"]!["hero"]![0]!["lv"]!);
                }
                serials = B64(string.Join(',', content.Tiers["2:2"].Materials.Select(x => x.Id)));
                finalRequest = $"UpgradeHeroTier?heroGroupID=2&isn={serials}&cKey=t3";
                final = await Send(client, finalRequest, token, key);
                Assert.Equal(1000236, (long)final["desc"]!["hero"]!["id"]!);
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                Assert.True(JsonNode.DeepEquals(final, await Send(client, finalRequest, token, key)));
                var login = await Send(client, "Login?", token, key, true);
                var hero = login["desc"]!["heroList"]!.AsArray().Single(x => (int)x!["gid"]! == 2)!;
                Assert.Equal(1000236, (long)hero["id"]!); Assert.Equal(70, (int)hero["lv"]!); Assert.Equal(6, (int)hero["pg"]!);
                Assert.Equal((long)final["desc"]!["ugi"]!["gcoin"]!, (long)login["desc"]!["ugi"]!["gcoin"]!);
            }
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task EncryptedTierThreeHulkEvolutionPersistsAndReplaysAfterHostRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-hulk-tier4-http", Guid.NewGuid().ToString("N"));
        string token, key;
        JsonObject upgraded;
        var request = $"UpgradeHeroTier?heroGroupID=2&isn={B64("1001,1002,1003,1004")}&cKey=hulk-t4";
        try
        {
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                await accounts.CreateAsync("T3 Hulk HTTP fixture");
                var session = await accounts.OpenSelectedGameSessionAsync();
                token = session.Binding.Token; key = session.PacketKey;
                var higher = server.Services.GetRequiredService<HigherGrowthContent>();
                var basic = server.Services.GetRequiredService<HeroGrowthContent>();
                var equipment = server.Services.GetRequiredService<EquipmentContent>();
                var rule = higher.Tiers["2:3"];
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    var details = basic.Summons[2].Hero.DeepClone().AsObject();
                    foreach (var field in new[] { "id", "lv", "exp" }) details.Remove(field);
                    details["grade"] = 6; details["aLv"] = 6; details["pg"] = 12;
                    details["mLv"] = 80; details["psp"] = 0; details["rpup"] = 0;
                    details["skill"] = new JsonArray(100020110, 100020210, 100020310, 100023101, 100020510, 100022610);
                    foreach (var gear in details["equipments"]!.AsArray())
                        gear!["id"] = equipment.Equipment.Values.Single(x => x.Group == 2 && x.Rank == 30
                            && x.Slot == (int)gear["type"]!).Id;
                    account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = 1000236,
                        Level = 80, DetailsJson = details.ToJsonString() });
                    account.Balances.Single(x => x.Resource == "gcoin").Amount = 6000000;
                    var profile = account.Progress.Single(x => x.Name == "accountInfo");
                    var info = JsonNode.Parse(profile.ValueJson)!.AsObject();
                    info["repHeroId"] = 1000236; info["heroID"]![0] = 1000236;
                    profile.ValueJson = info.ToJsonString();
                    account.Items.Clear();
                    for (var i = 0; i < rule.Materials.Count; i++)
                    {
                        var material = rule.Materials[i];
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 1001 + i,
                            ItemId = material.Id, ItemType = material.Type, Quantity = material.Quantity,
                            DetailsJson = "{\"lockYN\":0}" });
                    }
                    return new JsonObject();
                });
                upgraded = await Send(client, request, token, key);
                Assert.Equal(1000246, (long)upgraded["desc"]!["hero"]!["id"]!);
                Assert.Equal(1000000, (long)upgraded["desc"]!["coin"]!);
                Assert.Equal(rule.Materials.Count, upgraded["desc"]!["item"]!.AsArray().Count);
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                Assert.True(JsonNode.DeepEquals(upgraded, await Send(client, request, token, key)));
                var login = await Send(client, "Login?", token, key, true);
                var hero = login["desc"]!["heroList"]!.AsArray().Single(x => (int)x!["gid"]! == 2)!;
                Assert.Equal(1000246, (long)hero["id"]!);
                Assert.Equal(80, (int)hero["lv"]!); Assert.Equal(12, (int)hero["pg"]!);
                Assert.Equal(100020110, (int)hero["skill"]![0]!);
                Assert.Equal(1000000, (long)login["desc"]!["ugi"]!["gcoin"]!);
                var inventory = await Send(client, "SyncData?", token, key);
                foreach (var id in new[] { 1320001, 1330001, 1330002, 1330003 })
                    Assert.DoesNotContain(inventory["desc"]!["inventory"]!.AsArray(), x => (int)x!["id"]! == id);
            }
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task CombinedPhase26HeroGrowthPersistsInOneAccountAcrossRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-hero-closure-http", Guid.NewGuid().ToString("N"));
        string token, key;
        var lastRequest = "UseItem?itemType=362&isn=9961&heroGroupID=2&cKey=phase26-potential-14";
        JsonObject last;
        try
        {
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                await accounts.CreateAsync("Growth closure fixture");
                var session = await accounts.OpenSelectedGameSessionAsync();
                token = session.Binding.Token; key = session.PacketKey;
                var higher = server.Services.GetRequiredService<HigherGrowthContent>();
                var closure = server.Services.GetRequiredService<HeroClosureContent>();
                var equipment = server.Services.GetRequiredService<EquipmentContent>();
                var basic = server.Services.GetRequiredService<HeroGrowthContent>();
                var beforeAwake = higher.Heroes[1000926];
                var awakening = closure.AwakeningPaths[beforeAwake.Id];
                var native = higher.Heroes[1019901];
                var targetNative = closure.NativeRanks[1019902];
                var mastery = closure.NativeMasteries["199:1"];
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    void AddHero(HigherHero h, int level, int potential, int masteryLevel, int rank)
                    {
                        account.Characters.RemoveAll(c => (int?)JsonNode.Parse(c.DetailsJson)?["gid"] == h.Group);
                        var d = basic.Summons[2].Hero.DeepClone().AsObject();
                        foreach (var field in new[] { "id", "lv", "exp" }) d.Remove(field);
                        d["gid"] = h.Group; d["grade"] = h.Grade; d["aLv"] = masteryLevel; d["pg"] = potential;
                        d["mLv"] = level < 60 ? h.MaximumLevel : level;
                        d["psp"] = 0; d["rpup"] = 0;
                        d["skill"] = new JsonArray(h.Skills.Take(6).Where(x => x > 0)
                            .Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
                        foreach (var gear in d["equipments"]!.AsArray())
                        {
                            gear!["gid"] = h.Group;
                            gear["id"] = equipment.Equipment.Values.Single(x => x.Group == h.Group
                                && x.Slot == (int)gear["type"]! && x.Rank == rank).Id;
                        }
                        account.Characters.Add(new AccountCharacter { AccountId = account.Id,
                            CharacterId = h.Id, Level = level, DetailsJson = d.ToJsonString() });
                    }

                    AddHero(higher.Heroes[1000246], 80, 12, 6, 30);
                    AddHero(beforeAwake, 70, 6, 6, 25);
                    AddHero(native, 1, 0, 0, 0);
                    AddHero(higher.Heroes[1024101], 1, 0, 0, 0);
                    AddHero(higher.Heroes[1001726], 60, 0, 6, 20);
                    AddHero(higher.Heroes[1001306], 60, 0, 6, 20);
                    var profile = account.Progress.Single(x => x.Name == "accountInfo");
                    var info = JsonNode.Parse(profile.ValueJson)!.AsObject();
                    info["repHeroId"] = beforeAwake.Id; info["heroID"]![0] = beforeAwake.Id;
                    profile.ValueJson = info.ToJsonString();

                    var cashHero = account.Characters.Single(x => (int)JsonNode.Parse(x.DetailsJson)!["gid"]! == 1);
                    var cashDetails = JsonNode.Parse(cashHero.DetailsJson)!.AsObject();
                    cashDetails["pg"] = 1; cashDetails["attrLv"] = 0;
                    cashDetails["equipments"]![0]!["id"] = equipment.Equipment.Values.Single(x =>
                        x.Group == 1 && x.Slot == 1 && x.Rank == 5).Id;
                    cashDetails["equipments"]![0]!["opt"] = "";
                    cashHero.DetailsJson = cashDetails.ToJsonString();
                    account.Balances.Single(x => x.Resource == "gcashFree").Amount = 100;
                    account.Balances.Single(x => x.Resource == "gcashPay").Amount = 500;
                    account.Balances.Single(x => x.Resource == "gcoin").Amount = 100_000_000;
                    account.Items.Clear();
                    var relevant = closure.AwakeningPrices["9:1"].Materials
                        .Concat(closure.AwakeningPrices["9:2"].Materials)
                        .Concat(Enumerable.Range(awakening.Skill + 1, closure.AwakeSkillCap - 1)
                            .SelectMany(x => closure.AwakenedSkillPrices[x].Materials));
                    foreach (var i in relevant.Select(x => (x.Id, x.Type))
                        .Concat(new[] { (9941, 360), (9961, 362), (3601, 320), (3331, 337), (3323, 336), (3991, 330), (2901, 314), (1000002, 100),
                            (1070001, closure.ItemTypes[1070001]),
                            (targetNative.MapId, closure.ItemTypes[targetNative.MapId]), (mastery.MaterialId, mastery.MaterialType) })
                        .DistinctBy(x => x.Item1))
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = i.Item1,
                            ItemId = i.Item1, ItemType = i.Item2, Quantity = i.Item2 >= 300 ? 1 : 100_000, DetailsJson = "{}" });
                    return new JsonObject();
                });

                var opened = await Send(client, "UseItem?itemType=360&isn=9941&heroGroupID=2&cKey=phase26-potential-open", token, key);
                Assert.Equal(13, (int)opened["desc"]!["hero"]!["pg"]!);
                last = await Send(client, lastRequest, token, key);
                Assert.Equal(82, (int)last["desc"]!["hero"]!["lv"]!);
                Assert.Equal(0, (int)last["desc"]!["qty"]!);

                var cap = native.MaximumLevel;
                var totalExp = Enumerable.Range(1, cap - 1)
                    .Sum(lv => higher.Thresholds[$"{native.Status}:{native.Grade}:{lv}"]);
                var fragmentExp = closure.NativeFragmentExperience[native.Id];
                var fragments = (totalExp + fragmentExp - 1) / fragmentExp;
                var nlv = await Send(client, $"T2UseHeroMap?heroGroupID=199&cnt={fragments}&data={B64($"1000002-{fragments}")}&cKey=phase26-native", token, key);
                var leveled = nlv["desc"]!["hero"]![0]!;
                Assert.Equal(cap, (int)leveled["lv"]!);
                Assert.Equal(0, (long)leveled["exp"]!);
                Assert.All(leveled["equipments"]!.AsArray(), equipped =>
                    Assert.Equal(5, equipment.Equipment[(int)equipped!["id"]!].Rank));
                Assert.Equal(100_000 - fragments, (long)nlv["desc"]!["item"]![0]!["qty"]!);
                var t3level = await Send(client, $"T2UseHeroMap?heroGroupID=241&cnt=2&data={B64("1070001-2")}&cKey=phase26-native-t3", token, key);
                Assert.True((int)t3level["desc"]!["hero"]![0]!["lv"]! > 1);
                var ranked = await Send(client, $"EvolveHeroMulti?heroGroupID=199&targetGrade=2&materialISNList={B64(targetNative.MapId.ToString())}&cKey=phase26-native-rank", token, key);
                Assert.Equal(targetNative.HeroId, (long)ranked["desc"]!["id"]!);
                Assert.Equal(100_000 - targetNative.MapQuantity, (long)ranked["desc"]!["updateItems"]![0]!["qty"]!);
                var mastered = await Send(client, $"AwakenHeroMulti?heroGroupID=199&targetAwakeLv=1&heroMapISN=0&artefactISN={mastery.MaterialId}&cKey=phase26-native-mastery", token, key);
                Assert.Equal(1, (int)mastered["desc"]!["aLv"]!);
                Assert.Equal(100_000 - mastery.MaterialQuantity, (long)mastered["desc"]!["aQty"]!);

                var watched = await Send(client, $"{HeroAwakeningService.Unlock}?heroGroupID=9&heroID={beforeAwake.Id}&isn={B64(string.Join(',', closure.AwakeningPrices["9:1"].Materials.Select(x => x.Id)))}&cKey=phase26-awake", token, key);
                Assert.Equal(awakening.Skill, (int)watched["desc"]!["skill"]![6]!);
                var max = awakening.Skill / 100 * 100 + closure.AwakeSkillCap;
                var skillItems = Enumerable.Range(awakening.Skill + 1, max - awakening.Skill)
                    .SelectMany(x => closure.AwakenedSkillPrices[x].Materials).Select(x => x.Id).Distinct();
                var skilled = await Send(client, $"{HeroAwakeningService.Enhance}?heroGroupID=9&heroID={beforeAwake.Id}&skillIDs={B64($"{awakening.Skill}-{max}")}&isn={B64(string.Join(',', skillItems))}&cKey=phase26-skill", token, key);
                Assert.Equal(max, (int)skilled["desc"]!["skill"]![6]!);
                var transcend = await Send(client, $"{HeroAwakeningService.Transcend}?heroGroupID=9&heroID={beforeAwake.Id}&isn={B64(string.Join(',', closure.AwakeningPrices["9:2"].Materials.Select(x => x.Id)))}&cKey=phase26-transcend", token, key);
                Assert.Equal(awakening.Target, (long)transcend["desc"]!["hero"]!["id"]!);
                Assert.Equal(awakening.Target, (long)transcend["desc"]!["repHeroId"]!);

                var voucher = await Send(client, "UseItem?itemType=330&isn=3991&heroGroupID=17&cKey=phase26-transcend-voucher", token, key);
                Assert.Equal(1001736, (long)voucher["desc"]!["hero"]!["id"]!);
                Assert.Equal(0, (long)voucher["desc"]!["qty"]!);
                Assert.Equal(70, (int)voucher["desc"]!["hero"]!["lv"]!);
                var t2voucher = await Send(client, "UseItem?hgi=13&hi=1001306&itemType=314&isn=2901&cKey=phase26-t2-voucher", token, key);
                Assert.Equal(1001326, (long)t2voucher["desc"]!["id"]!);
                Assert.Equal(0, (long)t2voucher["desc"]!["itemQty"]!);

                var paid = await Send(client, "EnchantEquipment?heroGroupID=1&equipType=1&useCash=1&isn=&cKey=phase26-cash", token, key);
                Assert.Equal(6, equipment.Equipment[(int)paid["desc"]!["equipItem"]!["id"]!].Rank);
                var continued = await Send(client, "AutoEnchantEquipment?heroGroupID=1&equipType=1&useCash=1&cKey=phase26-cash-more", token, key);
                Assert.Equal(7, equipment.Equipment[(int)continued["desc"]!["equipItem"]!["id"]!].Rank);
                Assert.Equal(1, (int)continued["desc"]!["tryCount"]!);
                Assert.Empty(continued["desc"]!["item"]!.AsArray());

                var typed = await Send(client, "UseItem?itemType=320&isn=3601&heroGroupID=1&cKey=phase26-type", token, key);
                Assert.Equal(1, (int)typed["desc"]!["attrLv"]!);
                typed = await Send(client, "UseItem?itemType=337&isn=3331&heroGroupID=1&cKey=phase26-premium-type", token, key);
                Assert.Equal(2, (int)typed["desc"]!["attrLv"]!);
                typed = await Send(client, "UseItem?itemType=336&isn=3323&heroGroupID=1&cKey=phase26-normal-premium-type", token, key);
                Assert.Equal(3, (int)typed["desc"]!["attrLv"]!);
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var login = await Send(client, "Login?", token, key, true);
                var desc = login["desc"]!;
                var heroes = desc["heroList"]!.AsArray();
                JsonNode H(int group) => heroes.Single(x => (int)x!["gid"]! == group)!;
                Assert.Equal(14, (int)H(2)["pg"]!);
                Assert.Equal(82, (int)H(2)["lv"]!);
                Assert.Equal(1, (int)H(199)["aLv"]!);
                Assert.Equal(1019902, (long)H(199)["id"]!);
                Assert.Equal(40, (int)H(199)["lv"]!);
                Assert.Equal(1000936, (long)H(9)["id"]!);
                Assert.Equal(1000936, (long)desc["accountInfo"]!["repHeroId"]!);
                Assert.Equal(3, (int)H(1)["attrLv"]!);
                Assert.Equal(1001326, (long)H(13)["id"]!);
                Assert.Equal(1001736, (long)H(17)["id"]!);
                Assert.True((int)H(241)["lv"]! > 1);
                Assert.True(JsonNode.DeepEquals(last, await Send(client, lastRequest, token, key)));
            }
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static string B64(string text) => Convert.ToBase64String(Encoding.ASCII.GetBytes(text));
    private static async Task<JsonObject> Send(HttpClient client, string text, string token, string key, bool compressed = false)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(text, key, token)), "bin", "packet.bin");
        using var response = await client.PostAsync("/NM/FF", form); response.EnsureSuccessStatusCode();
        var result = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), key, compressed))!.AsObject();
        Assert.Equal(0, (int)result["err"]!); return result;
    }
    private sealed class Server(string path) : WebApplicationFactory<Program>
    { protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", path); }
}
