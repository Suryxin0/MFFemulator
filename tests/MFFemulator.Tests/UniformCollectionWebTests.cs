using System.Net;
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

public sealed partial class UniformWebTests
{
    private const int AwardGroup = 29010;
    private const int AwardUniformGroup = 10500164;

    [Fact]
    public async Task CollectionRegistrationAndGoldClaimPreserveHistoryAcrossRollbackAndRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-uniform-collection", Guid.NewGuid().ToString("N"));
        const int group = 4010;
        var claim = $"GetCostumeCollectionCompleteReward?collectionGroupID={group}&cKey=claim";
        GameSession session;
        long finalGold;
        try
        {
            await using (var server = new Server(directory))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                await admin.CreateAsync("Uniform collection history");
                session = await admin.OpenSelectedGameSessionAsync();
                var definition = server.Services.GetRequiredService<UniformCollectionContent>().Groups[group];
                var uniforms = RequiredUniforms(server, definition);
                var second = uniforms[1];
                var lower = server.Services.GetRequiredService<UniformContent>().At(second.Group, 1)!;
                await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    AddOwned(account, [uniforms[0], lower]);
                    AddOwned(account, [second], trial: true);
                    var history = new JsonArray(new JsonObject { ["group"] = 123456, ["theme"] = 123,
                        ["isReward"] = true, ["costumeList"] = new JsonArray(), ["unknown"] = "preserve" });
                    account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "ccList", ValueJson = history.ToJsonString() });
                    account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "ccLimitIDList", ValueJson = "[1]" });
                    return new();
                });
                var ownedBefore = Saved((await admin.LoadGameAccountAsync(session.Binding))!, "costumeInfo");
                var firstRequest = Registration(group, uniforms[0], uniforms[0].Item);
                var first = (await Send(client, session, firstRequest))["desc"]!;
                Assert.Equal(uniforms[0].Item, (int)Assert.Single(CollectionRow(first, group)["costumeList"]!.AsArray())!);
                await Send(client, session, Registration(group, second, lower.Item), expected: 1);
                await Send(client, session, Registration(group, second, second.Item), expected: 1);
                await Send(client, session, claim, expected: 1);
                Assert.Equal(ownedBefore, Saved((await admin.LoadGameAccountAsync(session.Binding))!, "costumeInfo"));

                await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    AddOwned(account, uniforms.Skip(1));
                    return new();
                });
                foreach (var requirement in uniforms.Skip(1))
                    await Send(client, session, Registration(group, requirement, requirement.Item));
                var replay = (await Send(client, session, firstRequest))["desc"]!;
                Assert.Equal(definition.Uniforms, CollectionRow(replay, group)["costumeList"]!.AsArray().Select(item => (int)item!));
                Assert.Equal("preserve", (string?)CollectionRow(replay, 123456)["unknown"]);

                var current = (await admin.LoadGameAccountAsync(session.Binding))!;
                var initialGold = current.Balances.Single(row => row.Resource == "gcoin").Amount;
                var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var db = await factory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER abort_collection BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture failure'); END");
                await Send(client, session, claim, expectedStatus: HttpStatusCode.BadRequest);
                var rolledBack = (await admin.LoadGameAccountAsync(session.Binding))!;
                Assert.Equal(initialGold, rolledBack.Balances.Single(row => row.Resource == "gcoin").Amount);
                Assert.Equal(Saved(current, "ccList"), Saved(rolledBack, "ccList"));
                await using (var db = await factory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER abort_collection");
                var reward = (await Send(client, session, claim))["desc"]!;
                Assert.False((bool)reward["isSendMail"]!);
                Assert.True((bool)CollectionRow(reward, group)["isReward"]!);
                finalGold = (long)reward["ugi"]!["gcoin"]!;
                Assert.Equal(initialGold + definition.Reward.Quantity, finalGold);
                var duplicate = (await Send(client, session, claim.Replace("cKey=claim", "cKey=new")))["desc"]!;
                Assert.Empty(duplicate["rewardList"]!.AsArray());
                Assert.Equal(finalGold, (long)duplicate["ugi"]!["gcoin"]!);

                var isolated = await admin.CreateAsync("Uniform collection isolated");
                await admin.SelectAsync(isolated);
                var other = await admin.OpenSelectedGameSessionAsync();
                await Send(client, other, claim, expected: 1);
                Assert.Empty((await Send(client, other, "Login?", compressed: true))["desc"]!["ccList"]!.AsArray());
            }

            await using var restarted = new Server(directory);
            using var reopened = restarted.CreateClient();
            var login = (await Send(reopened, session, "Login?", compressed: true))["desc"]!;
            Assert.True((bool)CollectionRow(login, group)["isReward"]!);
            Assert.Equal(1, (int)login["ccLimitIDList"]![0]!);
            Assert.Equal("preserve", (string?)CollectionRow(login, 123456)["unknown"]);
            var retried = (await Send(reopened, session, claim))["desc"]!;
            Assert.Equal(finalGold, (long)retried["ugi"]!["gcoin"]!);
            Assert.Equal(3, (int)Assert.Single(retried["rewardList"]!.AsArray())!["type"]!);
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task CollectionRewardsGrantCurrentItemsCurrencyMailAndMythicCostume()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-uniform-collection-rewards", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            await admin.CreateAsync("Uniform collection reward fixture");
            var session = await admin.OpenSelectedGameSessionAsync();
            var definitions = server.Services.GetRequiredService<UniformCollectionContent>().Groups;
            var groups = new[] { 1010, 2010, 1020, 1030, AwardGroup }.Select(group => definitions[group]).ToArray();
            var owned = groups.SelectMany(group => RequiredUniforms(server, group)).DistinctBy(row => row.Item);
            var inventory = server.Services.GetRequiredService<RewardInventory>();
            var mailbox = server.Services.GetRequiredService<MailboxContent>();
            var mailService = server.Services.GetRequiredService<MailboxService>();
            Assert.Equal(90, definitions.Count);
            foreach (var reward in definitions.Values.Select(row => row.Reward).Distinct())
                switch (reward.Type)
                {
                    case 100: Assert.True(inventory.CanAdd(reward.Value), $"Item {reward.Value}"); break;
                    case 300: mailService.ValidateRandomPool(reward.Value); break;
                    case 307: Assert.All(mailbox.Selectors[reward.Value], entry => Assert.True(inventory.CanAdd(entry.Value))); break;
                }
            var heroes = server.Services.GetRequiredService<HigherGrowthContent>();
            await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                AddOwned(account, owned);
                AddHero(account, heroes, 164, tier: 2);
                return new();
            });
            var before = (await admin.LoadGameAccountAsync(session.Binding))!;
            foreach (var group in groups)
                await RegisterGroup(client, session, server, group);
            var crystals = await ClaimGroup(client, session, 1010);
            Assert.Equal(before.Balances.Single(row => row.Resource == "gcashFree").Amount + definitions[1010].Reward.Quantity,
                (long)crystals["ugi"]!["gcashFree"]!);

            var fixedItem = await ClaimGroup(client, session, 2010);
            var item = definitions[2010].Reward;
            Assert.Equal(before.Items.Where(row => row.ItemId == item.Value).Sum(row => row.Quantity) + item.Quantity,
                fixedItem["updateItemList"]!.AsArray().Where(row => (int)row!["id"]! == item.Value).Sum(row => (long)row!["qty"]!));

            Assert.True((bool)(await ClaimGroup(client, session, 1020))["isSendMail"]!);
            Assert.True((bool)(await ClaimGroup(client, session, 1030))["isSendMail"]!);
            var messages = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            var selector = Assert.Single(messages, row => (int?)row?["aType"] == 307 && (int?)row?["aID"] == 2196)!;
            var selectedItem = mailbox.Selectors[2196][0];
            var selected = (await Send(client, session,
                $"AcquireMailItem?mailNo={selector["no"]}&pickItemID={selectedItem.Value}&chosenType=2&cKey=collection-selector"))["desc"]!;
            Assert.Equal(selectedItem.Value, (int)Assert.Single(selected["attachList"]!.AsArray())!["value"]!);

            var box = Assert.Single(messages, row => (int?)row?["aType"] == 300 && (int?)row?["aID"] == 1110)!;
            var opened = (await Send(client, session,
                $"AcquireMailItem?mailNo={box["no"]}&pickItemID=-1&chosenType=2&cKey=collection-box"))["desc"]!["sendMailItem"]!;
            messages = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            var gift = Assert.Single(messages, row => (int?)row?["sType"] == 35 && (int?)row?["aID"] == (int)opened["value"]!)!;
            await Send(client, session, $"AcquireMailItem?mailNo={gift["no"]}&chosenType=2&cKey=collection-box-gift");

            var costume = Assert.Single((await ClaimGroup(client, session, AwardGroup))["newCostume"]!.AsArray())!;
            var itemId = definitions[AwardGroup].Reward.Value;
            Assert.Equal(itemId, (int)costume["cosID"]!);
            Assert.Equal(6, (int)costume["cosGrade"]!);
            Assert.Equal(5, ((string)costume["cosOpts"]!).Split(',').Length);
            var initialDeadpool = Hero(before, 164).CharacterId;
            var equip = (await Send(client, session, $"EquipCostume?heroGroupID=164&heroID={initialDeadpool}&costumeID={itemId}&cKey=collection-equip"))["desc"]!;
            Assert.Equal(AwardUniformGroup, heroes.Heroes[(long)equip["id"]!].Uniform);
            var login = (await Send(client, session, "Login?", compressed: true))["desc"]!;
            Assert.Equal(itemId, (int)Assert.Single(login["costumeInfo"]!.AsArray(), row => (int?)row?["cosGID"] == AwardUniformGroup)!["cosID"]!);
            Assert.Equal(itemId, (int)Assert.Single(login["heroList"]!.AsArray(), row => (int?)row?["gid"] == 164)!["cosID"]!);
            var replayedCostume = Assert.Single((await ClaimGroup(client, session, AwardGroup))["newCostume"]!.AsArray())!;
            Assert.Equal(1, (int)replayedCostume["equipYN"]!);
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public async Task CollectionRewardPreservesAnOwnedHistoricalCostume(int grade)
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-uniform-collection-owned", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            await admin.CreateAsync("Imported costume fixture");
            var session = await admin.OpenSelectedGameSessionAsync();
            var group = server.Services.GetRequiredService<UniformCollectionContent>().Groups[AwardGroup];
            var historical = server.Services.GetRequiredService<UniformContent>().At(AwardUniformGroup, grade)!;
            await admin.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
            {
                AddOwned(account, RequiredUniforms(server, group).Append(historical));
                return new();
            });
            var original = Saved((await admin.LoadGameAccountAsync(session.Binding))!, "costumeInfo");
            await RegisterGroup(client, session, server, group);
            var claimed = await ClaimGroup(client, session, group.Group);
            Assert.True((bool)CollectionRow(claimed, group.Group)["isReward"]!);
            Assert.Null(claimed["newCostume"]);
            Assert.Empty(claimed["rewardList"]!.AsArray());
            Assert.Equal(original, Saved((await admin.LoadGameAccountAsync(session.Binding))!, "costumeInfo"));
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static UniformRule[] RequiredUniforms(Server server, UniformCollectionGroup group)
    {
        var items = server.Services.GetRequiredService<UniformContent>().Upgrades.Values.ToDictionary(row => row.Item);
        return group.Uniforms.Select(item => items[item]).ToArray();
    }

    private static async Task RegisterGroup(HttpClient client, GameSession session, Server server, UniformCollectionGroup group)
    {
        foreach (var row in RequiredUniforms(server, group))
            await Send(client, session, Registration(group.Group, row, row.Item));
    }

    private static string Registration(int group, UniformRule required, int owned) =>
        $"RegisterCostumeCollection?collectionGroupID={group}&registerCostumeID={required.Item}&heroGroupID={required.HeroGroup}&costumeID={owned}&cKey=reg-{group}-{owned}";

    private static async Task<JsonNode> ClaimGroup(HttpClient client, GameSession session, int group) =>
        (await Send(client, session, $"GetCostumeCollectionCompleteReward?collectionGroupID={group}&cKey=claim-{group}"))["desc"]!;

    private static JsonNode CollectionRow(JsonNode desc, int group) =>
        Assert.Single(desc["ccList"]!.AsArray(), row => (int?)row?["group"] == group)!;

    private static string Saved(Account account, string field) => account.Progress.Single(row => row.Name == field).ValueJson;

    private static void AddOwned(Account account, IEnumerable<UniformRule> uniforms, bool trial = false)
    {
        var index = account.Progress.Single(row => row.Name == "costumeInfo");
        var state = JsonNode.Parse(index.ValueJson)!.AsArray();
        foreach (var row in uniforms)
            state.Add(new JsonObject { ["gid"] = row.HeroGroup, ["cosID"] = row.Item, ["cosGID"] = row.Group,
                ["cosGrade"] = row.Grade, ["cosExp"] = 0, ["equipYN"] = 0, ["isTrial"] = trial,
                ["cosOpts"] = string.Join(',', Enumerable.Repeat("0-0-0", row.Grade - 1)), ["fixture"] = true });
        index.ValueJson = state.ToJsonString();
    }
}
