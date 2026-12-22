using System.Text.Json.Nodes;
using System.Text;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MFFemulator.Infrastructure.Persistence;

namespace MFFemulator.Tests;

public sealed class Iso8DeckWebTests
{
    [Fact]
    public async Task InventoryLockBatchSaleAndConversionPersistAcrossHostRestartWithoutDoubleCharging()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-iso8-inventory", Guid.NewGuid().ToString("N"));
        try
        {
            string token, key;
            const string lockSale = "ItemLockAndUnLock?isn=93001&ltype=1&cKey=lock-sale";
            var sale = $"SellSeveralItems?isnList={B64("93001:1,93004:2")}&cKey=sale";
            var conversion = $"ConvertItem?materialISN={B64("93002,93003")}&cKey=convert";
            JsonNode saleReceipt, conversionReceipt;
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                await accounts.CreateAsync("ISO-8 inventory fixture");
                var session = await accounts.OpenSelectedGameSessionAsync();
                (token, key) = (session.Binding.Token, session.PacketKey);
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    account.Balances.Single(x => x.Resource == "gcoin").Amount = 10_000;
                    Add(account, 93001, 20001001, 200, 1, 0);
                    Add(account, 93002, 20001001, 200, 1, 1);
                    Add(account, 93003, 20101001, 201, 1, 0);
                    Add(account, 93004, 7101, 319, 5, 0);
                    Add(account, 93005, 20001001, 200, 1, 1);
                    Add(account, 93006, 20001001, 200, 1, 0);
                    return new JsonObject();
                });
                var locked = await Send(client, token, key, lockSale);
                Assert.Equal(1, (int)locked["lockYN"]!);
                var unlocked = await Send(client, token, key, "ItemLockAndUnLock?isn=93005&ltype=0&cKey=unlock");
                Assert.Equal(0, (int)unlocked["lockYN"]!);
                await Send(client, token, key, "ItemLockAndUnLock?isn=93006&ltype=1&cKey=lock");

                // A manual selection may include a locked stone; the lock is
                // not on its own a ban on an explicit sale or conversion.
                saleReceipt = await Send(client, token, key, sale);
                Assert.Empty(saleReceipt["fail"]!.AsArray());
                Assert.Equal(10_030, (long)saleReceipt["coin"]!);
                Assert.Equal(new long[] { 0, 3 }, saleReceipt["success"]!.AsArray().Select(x => (long)x!["itemQty"]!));
                conversionReceipt = await Send(client, token, key, conversion);
                var reward = Assert.Single(conversionReceipt["attachedItemList"]!.AsArray());
                Assert.Equal(7101, (int)reward!["value"]!);
                Assert.Equal(2, (int)reward["qty"]!);
                var update = Assert.Single(conversionReceipt["updateItemList"]!.AsArray());
                Assert.Equal(93004, (long)update!["isn"]!);
                Assert.Equal(5, (long)update["qty"]!);
                Assert.Equal(7_530, (long)conversionReceipt["ugi"]!["gcoin"]!);
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                Assert.True(JsonNode.DeepEquals(saleReceipt, await Send(client, token, key, sale)));
                Assert.True(JsonNode.DeepEquals(conversionReceipt, await Send(client, token, key, conversion)));
                var login = await Send(client, token, key, "Login?", compressed: true);
                var items = login["inventory"]!.AsArray();
                Assert.DoesNotContain(items, x => (long)x!["isn"]! is >= 93001 and <= 93003);
                Assert.Equal(5, (long)items.Single(x => (long)x!["isn"]! == 93004)!["qty"]!);
                Assert.Equal(0, (int)items.Single(x => (long)x!["isn"]! == 93005)!["lockYN"]!);
                Assert.Equal(1, (int)items.Single(x => (long)x!["isn"]! == 93006)!["lockYN"]!);
                Assert.Equal(7_530, (long)login["ugi"]!["gcoin"]!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task InventoryConversionRollsBackAndSharedRequestsDoNotConsumeForeignOrWornItems()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-iso8-inventory", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            await accounts.CreateAsync("ISO-8 inventory owner");
            var owner = await accounts.OpenSelectedGameSessionAsync();
            var heroId = await accounts.ExecuteAsync<string>(owner.Binding, (account, _) =>
            {
                account.Balances.Single(x => x.Resource == "gcoin").Amount = 10_000;
                Add(account, 93001, 20001001, 200, 1, 0);
                Add(account, 93002, 20001001, 200, 1, 0);
                return account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1)
                    .CharacterId.ToString();
            });
            await Send(client, owner.Binding.Token, owner.PacketKey,
                $"UseItem?isn=93002&itemType=200&heroID={heroId}&heroGroupID=1&isoDeckNo=1&slotNo=0&cKey=equip");
            var second = await accounts.CreateAsync("ISO-8 inventory other");
            await accounts.SelectAsync(second);
            var other = await accounts.OpenSelectedGameSessionAsync();
            var service = server.Services.GetRequiredService<Iso8Service>();
            var one = new ConvertIso8([93001]);
            var parameters = new Dictionary<string, string> { ["materialISN"] = B64("93001"), ["cKey"] = "atomic" };
            Assert.Null(await service.ChangeInventoryAsync(other.Binding, "ConvertItem", parameters, one));
            Assert.Null(await service.ChangeInventoryAsync(owner.Binding, "ConvertItem", parameters, new ConvertIso8([93001, 93002])));
            Assert.Null(await service.ChangeInventoryAsync(owner.Binding, "SellSeveralItems", parameters,
                new SellIso8(new Dictionary<long, long> { [93001] = 1, [1] = 1 })));
            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER FailInventoryReceipt BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT,'iso8 test'); END;");
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                service.ChangeInventoryAsync(owner.Binding, "ConvertItem", parameters, one));
            var state = (await accounts.LoadGameAccountAsync(owner.Binding))!;
            Assert.Equal(10_000, state.Balances.Single(x => x.Resource == "gcoin").Amount);
            Assert.Contains(state.Items, x => x.InstanceId == 93001);
            Assert.Contains(state.Items, x => x.InstanceId == 93002);
            Assert.DoesNotContain(state.Items, x => x.ItemId == 7101);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailInventoryReceipt;");
            var result = await Send(client, owner.Binding.Token, owner.PacketKey,
                $"ConvertItem?materialISN={parameters["materialISN"]}&cKey=atomic");
            Assert.Equal(8_750, (long)result["ugi"]!["gcoin"]!);
            var login = await Send(client, owner.Binding.Token, owner.PacketKey, "Login?", compressed: true);
            var hero = login["heroList"]!.AsArray().Single(x => (int?)x!["gid"] == 1)!;
            Assert.Equal("93002,0,0,0,0,0,0,0", (string?)hero["isoDeckList"]![0]!["slots"]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static string B64(string text) => Convert.ToBase64String(Encoding.ASCII.GetBytes(text));

    [Fact]
    public async Task OpeningSetPanelGetsReadOnlyPopularityWithTheRequestedHeroGroup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-iso8-test", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            await accounts.CreateAsync("ISO-8 ranking");
            var session = await accounts.OpenSelectedGameSessionAsync();
            var before = (await accounts.LoadGameAccountAsync(session.Binding))!;
            async Task<JsonNode> Rank(int group, long version = 0) => await Send(client,
                session.Binding.Token, session.PacketKey,
                $"UsedHeroRank?rankType=10&value1={group}&value2=0&version={version}&uID={session.Binding.AccountId}&cKey=rank");
            var hulk = await Rank(2);
            var captured = await Rank(49);
            var another = await Rank(244);
            Assert.Equal(2, (int)hulk["value1"]!);
            Assert.Equal(0, (int)hulk["value2"]!);
            Assert.Equal(10, (int)hulk["type"]!);
            Assert.Equal(1, (int)hulk["updated"]!);
            Assert.Equal(1789052400L, (long)hulk["version"]!);
            Assert.True(JsonNode.DeepEquals(hulk["ranks"], captured["ranks"]));
            Assert.Equal(20, hulk["ranks"]!.AsArray().Count);
            Assert.Equal(14, another["ranks"]!.AsArray().Count);
            Assert.Equal(42, (int)another["ranks"]![0]!["id"]!);
            Assert.Equal(3, (int)another["ranks"]![0]!["rank"]!);
            Assert.Equal(0, (int)another["ranks"]![0]!["ud"]!);
            Assert.Equal(23, hulk["nslc"]!.AsArray().Count);
            Assert.True(JsonNode.DeepEquals(hulk, await Rank(2, 1789052400L)));
            var after = (await accounts.LoadGameAccountAsync(session.Binding))!;
            Assert.Equal(before.UpdatedAt, after.UpdatedAt);
            Assert.Equal(before.Balances.Select(x => (x.Resource, x.Amount)), after.Balances.Select(x => (x.Resource, x.Amount)));
            Assert.Equal(before.Characters.Select(x => x.DetailsJson), after.Characters.Select(x => x.DetailsJson));
            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            Assert.Empty(await db.HeroGrowthReceipts.ToListAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(20706001, 207, 5, 4)]
    [InlineData(20106001, 201, 0, 4)]
    [InlineData(0, 0, 0, 5)]
    public async Task AwakenFourToFiveAcceptsMixedSixStarAndUltimateGrowthMaterials(
        int materialId, int materialType, int level, int boosters)
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-iso8-test", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            await accounts.CreateAsync("ISO-8 mixed materials");
            var session = await accounts.OpenSelectedGameSessionAsync();
            await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                account.Balances.Single(x => x.Resource == "gcoin").Amount = 1000000;
                Add(account, 91001, 20010001, 200, 1, 0, opt: "201410100-21-248");
                Add(account, 91002, 7106, 319, 8, 0);
                if (materialId != 0) Add(account, 91003, materialId, materialType, 1, 0, level);
                return new JsonObject();
            });
            var (token, key) = (session.Binding.Token, session.PacketKey);
            var materials = materialId == 0 ? $"91002-{boosters}" : $"91003-1,91002-{boosters}";
            var request = $"AwakenISO8?sourceISN=91001&materialISN={materials}&cnt={(materialId == 0 ? 1 : 2)}&tcnt=5&cKey=mixed";
            var result = await Send(client, token, key, request);
            Assert.Equal(materials, (string?)result["mISNq"]);
            Assert.Equal(91001, (long)result["item"]!["isn"]!);
            Assert.Equal(20011001, (int)result["item"]!["id"]!);
            Assert.Equal(708000L, (long)result["coin"]!);
            Assert.True(JsonNode.DeepEquals(result, await Send(client, token, key, request)));
            var after = await Send(client, token, key, "Login?", compressed: true);
            var inventory = after["inventory"]!.AsArray();
            Assert.Equal(8 - boosters, (long)inventory.Single(x => (long)x!["isn"]! == 91002)!["qty"]!);
            Assert.DoesNotContain(inventory, x => (long)x!["isn"]! == 91003);
            Assert.Equal(708000L, (long)after["ugi"]!["gcoin"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DeckEquipReplaceUnequipAndSetChangesSurviveRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-iso8-test", Guid.NewGuid().ToString("N"));
        try
        {
            string token, key;
            string unlock;
            JsonNode receipt;
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                await accounts.CreateAsync("ISO-8 fixture");
                var session = await accounts.OpenSelectedGameSessionAsync();
                (token, key) = (session.Binding.Token, session.PacketKey);
                var fixture = (await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    var hero = account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1);
                    account.Balances.Single(x => x.Resource == "gcashFree").Amount = 500;
                    account.Balances.Single(x => x.Resource == "gcoin").Amount = 100000;
                    Add(account, 91001, 20001001, 200, 1, 1);
                    Add(account, 91002, 20101001, 201, 1, 0);
                    Add(account, 91003, 3361, 340, 1, 0);
                    return new JsonObject { ["heroID"] = hero.CharacterId };
                }))!;
                var heroId = (long)fixture["heroID"]!;
                unlock = $"UnlockIsoDeck?heroGroupID=1&heroID={heroId}&cKey=unlock";

                receipt = await Send(client, token, key, unlock);
                Assert.Equal(2, (int)receipt["newDeck"]!["no"]!);
                Assert.Equal(400, (long)receipt["ugi"]!["gcashFree"]!);
                var switched = await Send(client, token, key, "ChangeISODeck?heroGroupID=1&isoDeckNo=2&cKey=switch");
                Assert.Equal(2, (int)switched["curIsoDeckNo"]!);
                var equipped = await Send(client, token, key, Equip(heroId, 91001, 200, 1));
                Assert.Equal(91001, (long)equipped["isn"]!);
                var replaced = await Send(client, token, key, Equip(heroId, 91002, 201, 2));
                Assert.Equal(91001, (long)replaced["isn"]!);
                Assert.Equal(1, (int)replaced["lockYN"]!);
                var removed = await Send(client, token, key, "UnequipISO8?heroGroupID=1&isoDeckNo=2&slotNo=0&cKey=remove");
                Assert.Equal(91002, (long)removed["isn"]!);
                Assert.Equal(350, (long)removed["ugi"]!["gcashFree"]!);
                var rolled = await Send(client, token, key, "ChangeISOSet?heroGroupID=1&isoDeckNo=2&auto=0&targetIds=&cKey=manual");
                Assert.Equal(10000, (long)rolled["spendCoin"]!);
                Assert.Equal(1, (int)rolled["tc"]!);
                var auto = await Send(client, token, key,
                    $"ChangeISOSet?heroGroupID=1&isoDeckNo=2&auto=1&targetIds={Convert.ToBase64String(Encoding.ASCII.GetBytes("2"))}&cKey=auto");
                Assert.Equal(1, (int)auto["acs"]!);
                Assert.Equal("2", (string?)auto["changeResult"]);
                var selected = await Send(client, token, key,
                    "UseItem?isn=91003&itemType=340&heroGroupID=1&targetSetID=42&isoDeckNo=2&cKey=select");
                Assert.Equal(42, (int)selected["newSetID"]!);
                Assert.Equal(0, (int)selected["qty"]!);
                await Send(client, token, key, Equip(heroId, 91001, 200, 3));
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                Assert.True(JsonNode.DeepEquals(receipt, await Send(client, token, key, unlock)));
                var login = await Send(client, token, key, "Login?", compressed: true);
                var hero = login["heroList"]!.AsArray().Single(x => (int?)x!["gid"] == 1)!;
                Assert.Equal(2, (int)hero["curIsoDeckNo"]!);
                Assert.Equal("91001,0,0,0,0,0,0,0", (string?)hero["isoDeckList"]![1]!["slots"]);
                Assert.Equal(42, (int)hero["isoDeckList"]![1]!["setID"]!);
                Assert.Equal(350, (long)login["ugi"]!["gcashFree"]!);
                Assert.Equal(80000, (long)login["ugi"]!["gcoin"]!);
                var sync = await Send(client, token, key, "SyncData?");
                var items = sync["inventory"]!.AsArray();
                Assert.Equal(1, (int)items.Single(x => (long)x!["isn"]! == 91001)!["wear"]!);
                Assert.Equal(0, (int)items.Single(x => (long)x!["isn"]! == 91002)!["wear"]!);
                Assert.DoesNotContain(items, x => (long)x!["isn"]! == 91003);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task WornStoneGrowthMovesCombinedSerialAndPreservesAwakenedSerial()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-iso8-test", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            await accounts.CreateAsync("ISO-8 growth fixture");
            var session = await accounts.OpenSelectedGameSessionAsync();
            var (token, key) = (session.Binding.Token, session.PacketKey);
            var fixture = (await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                var hero = account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1);
                account.Balances.Single(x => x.Resource == "gcoin").Amount = 2000000;
                Add(account, 91001, 20005001, 200, 1, 0, 4, 4900, "101510100-21-108");
                Add(account, 91002, 20005001, 200, 1, 0, 5, opt: "101510100-21-108");
                Add(account, 91003, 20001001, 200, 1, 0);
                Add(account, 91004, 7106, 319, 22, 0);
                Add(account, 91005, 7006, 304, 5, 0);
                return new JsonObject { ["heroID"] = hero.CharacterId };
            }))!;
            var heroId = (long)fixture["heroID"]!;
            await Send(client, token, key, $"UseItem?isn=91001&itemType=200&heroID={heroId}&heroGroupID=1&isoDeckNo=1&slotNo=0&cKey=equip");
            var enchanted = await Send(client, token, key, "EnchantISO8?sourceISN=91001&materialISN=91003-1&cnt=1&tcnt=1&isQuick=0&cKey=enchant");
            Assert.True((bool)enchanted["cri"]!);
            Assert.Equal(5, (int)enchanted["enLv"]!);
            Assert.Equal(0, (long)enchanted["enPt"]!);
            var combined = await Send(client, token, key,
                "CombineISO8?targetISN=91001&consumeISN=91002&targetSlot=0&isoDeckNo=1&heroGroupID=1&cKey=combine");
            var serial = (long)combined["isn"]!;
            Assert.True(serial > 91005);
            Assert.Equal(20006001, (int)combined["id"]!);
            Assert.Equal(1, (int)combined["wear"]!);
            Assert.Equal("101610100-21-148", (string?)combined["opt"]);
            Assert.Equal(1, (long)combined["stats"]![10]!);
            var maxed = await Send(client, token, key, $"EnchantISO8?sourceISN={serial}&materialISN=91005-5&cnt=1&tcnt=5&isQuick=0&cKey=max");
            Assert.Equal(5, (int)maxed["enLv"]!);
            var awaken = await Send(client, token, key,
                $"AwakenISO8?sourceISN={serial}&materialISN=91004-1&cnt=1&tcnt=1&materialSlot=0&isoDeckNo=1&heroID={heroId}&heroGroupID=1&cKey=awaken");
            Assert.Equal(20007001, (int)awaken["item"]!["id"]!);
            Assert.Equal("201110100-21-218", (string?)awaken["item"]!["opt"]);
            var directRequest = $"AwakenDirectISO8?sourceISN={serial}&materialISN=91004-20&cnt=1&tcnt=20&grade=12&cKey=direct";
            var direct = await Send(client, token, key, directRequest);
            Assert.Equal(serial, (long)direct["item"]!["isn"]!);
            Assert.Equal(20012001, (int)direct["item"]!["id"]!);
            Assert.Equal(1, (int)direct["item"]!["wear"]!);
            Assert.True(JsonNode.DeepEquals(direct, await Send(client, token, key, directRequest)));
            var reroll = await Send(client, token, key, $"ChangeOptionISO8?sourceISN={serial}&materialISN=91004&cKey=reroll");
            Assert.Equal(0, (int)reroll["updateItemList"]!["qty"]!);
            var login = await Send(client, token, key, "Login?", compressed: true);
            var heroRow = login["heroList"]!.AsArray().Single(x => (int?)x!["gid"] == 1)!;
            Assert.Equal($"{serial},0,0,0,0,0,0,0", (string?)heroRow["isoDeckList"]![0]!["slots"]);
            var inventory = login["inventory"]!.AsArray();
            Assert.DoesNotContain(inventory, x => (long)x!["isn"]! is >= 91001 and <= 91005);
            Assert.Equal(20012001, (int)inventory.Single(x => (long)x!["isn"]! == serial)!["id"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task BatchDoesNotChargeOrMoveItemsWhenReceiptWriteFailsAndOtherAccountStaysIsolated()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-iso8-test", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            await accounts.CreateAsync("ISO-8 batch fixture");
            var first = await accounts.OpenSelectedGameSessionAsync();
            await accounts.ExecuteAsync<JsonObject>(first.Binding, (account, _) =>
            {
                account.Balances.Single(x => x.Resource == "gcoin").Amount = 400000;
                for (var i = 0; i < 4; i++)
                    Add(account, 92001 + i, 20005001, 200, 1, 0, 5, opt: "101510100-1-110");
                return new JsonObject();
            });
            var secondId = await accounts.CreateAsync("ISO-8 non-owner fixture");
            await accounts.SelectAsync(secondId);
            var second = await accounts.OpenSelectedGameSessionAsync();
            var service = server.Services.GetRequiredService<Iso8Service>();
            var p = new Dictionary<string, string>
            {
                ["targetISNListStr"] = "92001,92002", ["consumeISNListStr"] = "92003,92004",
                ["isSameOption"] = "1", ["optionID1Str"] = "1", ["optionID2Str"] = "", ["cKey"] = "batch"
            };
            Assert.Null(await service.HandleAsync(second.Binding, "CombineISO8Multi", p));
            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER FailIso8 BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT,'iso8 test'); END;");
            await Assert.ThrowsAsync<DbUpdateException>(() => service.HandleAsync(first.Binding, "CombineISO8Multi", p));
            var afterFailure = (await accounts.LoadGameAccountAsync(first.Binding))!;
            Assert.Equal(400000, afterFailure.Balances.Single(x => x.Resource == "gcoin").Amount);
            Assert.Equal(4, afterFailure.Items.Count(x => x.InstanceId is >= 92001 and <= 92004));
            Assert.DoesNotContain(afterFailure.Progress, x => x.Name is "iso8Stats");
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailIso8;");
            var request = "CombineISO8Multi?" + string.Join('&', p.Select(x => $"{x.Key}={x.Value}"));
            var result = await Send(client, first.Binding.Token, first.PacketKey, request);
            Assert.Equal(216000, (long)result["coin"]!);
            Assert.Equal(2, (long)result["stats"]![10]!);
            Assert.All(result["newISO8ItemList"]!.AsArray(), x => Assert.Equal("101610100-1-148", (string?)x!["opt"]));
            Assert.True(JsonNode.DeepEquals(result, await Send(client, first.Binding.Token, first.PacketKey, request)));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AllCombineUsesPairedWireRequestAndReturnsBothOutputsAndConsumedSerials()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-iso8-test", Guid.NewGuid().ToString("N"));
        const string request = "AllCombineISO8?data=93001-93003,93002-93004&cnt=2&cKey=all-combine";
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            await accounts.CreateAsync("ISO-8 all combine fixture");
            var session = await accounts.OpenSelectedGameSessionAsync();
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                account.Balances.Single(x => x.Resource == "gcoin").Amount = 400000;
                for (var i = 0; i < 4; i++)
                    Add(account, 93001 + i, 20005001, 200, 1, 0, 5, opt: "101510100-1-110");
                return new JsonObject();
            });

            var result = await Send(client, session.Binding.Token, session.PacketKey, request);
            Assert.Equal(216000, (long)result["coin"]!);
            Assert.Equal(2, (long)result["stats"]![10]!);
            var mixed = result["mix"]!.AsArray();
            Assert.Equal(2, mixed.Count);
            Assert.All(mixed, x => Assert.Equal(20006001, (int)x!["id"]!));
            var changes = result["updateItemList"]!.AsArray();
            Assert.Equal(new long[] { 93001, 93003, 93002, 93004 },
                changes.Where(x => (long)x!["qty"]! == 0).Select(x => (long)x!["isn"]!));
            Assert.True(JsonNode.DeepEquals(result, await Send(client, session.Binding.Token, session.PacketKey, request)));
            var saved = (await accounts.LoadGameAccountAsync(session.Binding))!;
            Assert.DoesNotContain(saved.Items, x => x.InstanceId is >= 93001 and <= 93004);
            Assert.All(mixed, x => Assert.Contains(saved.Items, item => item.InstanceId == (long)x!["isn"]!));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static string Equip(long heroId, long isn, int type, int sequence) =>
        $"UseItem?isn={isn}&itemType={type}&heroID={heroId}&heroGroupID=1&isoDeckNo=2&slotNo=0&cKey=equip{sequence}";

    private static void Add(Account account, long isn, int id, int type, int quantity, int locked,
        int level = 0, int points = 0, string? opt = null) =>
        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = isn, ItemId = id, ItemType = type,
            Quantity = quantity, DetailsJson = new JsonObject
            {
                ["enPt"] = points, ["opt"] = opt ?? (type switch { 200 => "101110100-1-9", 201 => "102110100-1-9", _ => "" }),
                ["lockYN"] = locked, ["wear"] = 0, ["enLv"] = level
            }.ToJsonString() });

    private static async Task<JsonNode> Send(HttpClient client, string token, string key, string request, bool compressed = false)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(request, key, token)), "bin", "packet.bin");
        using var response = await client.PostAsync("/NM/FF", form);
        response.EnsureSuccessStatusCode();
        var value = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), key, compressed))!;
        Assert.Equal(0, (int)value["err"]!);
        return value["desc"]!;
    }

    private sealed class Server(string directory) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("MFF:DataDirectory", directory);
            builder.ConfigureTestServices(services => services.AddSingleton(provider =>
                new Iso8Service(provider.GetRequiredService<IHeroGrowthAccountStore>(),
                    provider.GetRequiredService<Iso8Content>(), _ => 0)));
        }
    }
}
