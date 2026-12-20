using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task EventTokenArchiveTracksPossessionAndSpentTokensAndClaimsOneGroupReward()
    {
        const int year = 2024, rewardId = 8273;
        const string claim = "GetCollectionTokenReward?groupID=2024&cKey=archive-2024";
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string token, key;
            JsonObject savedClaim;
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var services = server.Services;
                var tokenCatalog = services.GetRequiredService<StageCollectionContent>();
                Assert.Empty(tokenCatalog.Tokens[102024]);
                var definitions = tokenCatalog.Tokens[year].ToArray();
                Assert.NotEmpty(definitions);
                var stores = services.GetRequiredService<IGameMasterStore>();
                await stores.ExecuteManagementAsync(1, "archive-token-awards-fixture", (account, _) =>
                {
                    foreach (var definition in definitions)
                    {
                        var tokenItem = Assert.Single(InventoryChanges.Add(account, definition.ItemId,
                            EventTokenArchiveService.TokenItemType, 999, 1));
                        if (definition == definitions[0]) InventoryChanges.Consume(account, tokenItem, 1);
                    }
                    return new GameMasterMutation<bool>(true, "");
                });
                var states = (await Send(client, token, key, "GetCollectionTokenInfo?"))["ctInfo"]!.AsArray();
                var group = Assert.Single(states, row => (int?)row?["ctGId"] == year)!;
                Assert.Equal(definitions.Select(row => row.CollectionId), group["ctIds"]!.AsArray().Select(node => (int)node!));
                Assert.Equal(0, (int)group["ctRwd"]!);
                savedClaim = await Send(client, token, key, claim);
                Assert.Equal(rewardId, (int)savedClaim["ctrValue"]!);
                Assert.Equal(rewardId, (int)Assert.Single(savedClaim["updateItemList"]!.AsArray())!["id"]!);
                Assert.Equal(1, (int)Assert.Single(savedClaim["ctInfo"]!.AsArray(), row => (int?)row?["ctGId"] == year)!["ctRwd"]!);

                var administration = services.GetRequiredService<AccountAdministration>();
                var otherId = await administration.CreateAsync("No tokens");
                await administration.SelectAsync(otherId);
                var other = await administration.OpenSelectedGameSessionAsync();
                Assert.Empty((await Send(client, other.Binding.Token, other.PacketKey, "GetCollectionTokenInfo?"))["ctInfo"]!.AsArray());
            }

            await using var restarted = new WarServer(directory, _ => 0, clock);
            using var resumed = restarted.CreateClient();
            Assert.True(JsonNode.DeepEquals(savedClaim, await Send(resumed, token, key, claim)));
            var sync = await Send(resumed, token, key, "SyncData?");
            Assert.True(JsonNode.DeepEquals(savedClaim["ctInfo"], sync["ctInfo"]));
            Assert.Single(sync["inventory"]!.AsArray(), item => (int?)item?["id"] == rewardId);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task PermanentArchiveAllowsCurrentRecipesAndMilestonesOutsideTheOriginalDropModes()
    {
        const int group = 10220000, directPiece = 10220001, alternativesPiece = 10220002;
        const int chips = 1020005, firstBook = 1160001, secondBook = 1170001;
        const string claim = "GetCollectionReward?rewardID=10220100&cKey=archive-milestone";
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string token, key;
            JsonObject savedClaim;
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var services = server.Services;
                var archive = services.GetRequiredService<StageCollectionContent>();
                var rewards = services.GetRequiredService<RewardInventory>();
                Assert.All(archive.Rewards.Values.Where(row => row.RewardType > 0),
                    row => Assert.True(rewards.CanGrantFixed(row.RewardType, row.RewardValue), $"Archive reward {row.RewardId}"));
                Assert.Equal(group, archive.Pieces[alternativesPiece].CollectionGroupId);
                Assert.Empty(archive.StageDrops[280101]);
                Assert.Empty(archive.TypeDrops[41]);
                var gm = services.GetRequiredService<GameMasterService>();
                await gm.AdjustItemAsync(1, chips, 1200);
                await gm.AdjustItemAsync(1, firstBook, 350);
                await gm.AdjustItemAsync(1, secondBook, 315);
                var items = (await gm.ReadAccountAsync(1))!.Items;
                var direct = items.Where(row => row.ItemId == chips).MaxBy(row => row.Quantity)!;
                var first = items.Single(row => row.ItemId == firstBook);
                var second = items.Single(row => row.ItemId == secondBook);
                await services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "archive-history-fixture", (account, _) =>
                {
                    account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "stageCollection",
                        ValueJson = """{"pieces":{"10190002":1},"points":{"10190000":1},"futureField":{"keep":true}}""" });
                    return new GameMasterMutation<bool>(true, "");
                });

                var administration = services.GetRequiredService<AccountAdministration>();
                var binding = (await administration.ResolveGameSessionAsync(token))!.Binding;
                var rejected = await services.GetRequiredService<StageCollectionService>().ConvertAsync(
                    binding, alternativesPiece, 19, new Dictionary<long, long>
                    {
                        [first.InstanceId] = 350,
                        [second.InstanceId] = 314,
                    }, "short-materials", (_, _, _) => new JsonObject(), token: default);
                Assert.Null(rejected);
                var unchanged = (await gm.ReadAccountAsync(1))!.Items;
                Assert.Equal(350, unchanged.Single(row => row.InstanceId == first.InstanceId).Quantity);
                Assert.Equal(315, unchanged.Single(row => row.InstanceId == second.InstanceId).Quantity);

                var mixed = await Send(client, token, key, ArchiveConvert(alternativesPiece, 19,
                    $"{first.InstanceId}-350,{second.InstanceId}-315"));
                Assert.Equal(19, (int)mixed["convertResult"]!["qty"]!);
                Assert.Equal(2, mixed["updateItemList"]!.AsArray().Count);
                var converted = await Send(client, token, key, ArchiveConvert(directPiece, 6, $"{direct.InstanceId}-1200"));
                Assert.Equal(6, (int)converted["convertResult"]!["qty"]!);
                savedClaim = await Send(client, token, key, claim);
                Assert.Equal(1120001, (int)Assert.Single(savedClaim["attachedItemList"]!.AsArray())!["value"]!);
                Assert.Equal(25, (int)Assert.Single(savedClaim["collectionInfo"]!["cPList"]!.AsArray(),
                    row => (int?)row?["cGID"] == group)!["point"]!);
            }

            await using var restarted = new WarServer(directory, _ => 0, clock);
            using var resumed = restarted.CreateClient();
            Assert.True(JsonNode.DeepEquals(savedClaim, await Send(resumed, token, key, claim)));
            var sync = await Send(resumed, token, key, "SyncData?");
            Assert.Equal(19, (int)Assert.Single(sync["cList"]!.AsArray(), row => (int?)row?["cID"] == alternativesPiece)!["qty"]!);
            Assert.Equal(1, (int)Assert.Single(sync["cList"]!.AsArray(), row => (int?)row?["cID"] == 10190002)!["qty"]!);
            var reopened = restarted.Services.GetRequiredService<AccountAdministration>();
            var account = await reopened.LoadGameAccountAsync((await reopened.ResolveGameSessionAsync(token))!.Binding);
            var stored = JsonNode.Parse(account!.Progress.Single(row => row.Name == "stageCollection").ValueJson)!;
            Assert.True((bool)stored["futureField"]!["keep"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static string ArchiveConvert(int piece, int qty, string materials) =>
            $"ConvertCollection?collectionID={piece}&convertQty={qty}&material={Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(materials)))}&cKey=archive-{piece}";
    }

    [Fact]
    public async Task StageCollectionDropsConvertsAndClaimsOnceAcrossRestart()
    {
        const int stage = 360101, uru = 10190002, microphone = 10310002, group = 10310000;
        const int cardId = 300000716, cardSerial = 700_000, blackVortexPiece = 10070002;
        const string rewardRequest = "GetCollectionReward?rewardID=10310100&cKey=collection-reward";
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        var roll = 10;
        try
        {
            string token, key, finishRequest, conversionRequest;
            JsonObject savedDrop, savedConversion, savedClaim;
            await using (var server = new WarServer(directory, upper => upper == 100 ? roll : 0, clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "collect-test-start", (account, _) =>
                {
                    var fragment = account.Progress.Single(row => row.Name == "stagePlayInfo");
                    var info = JsonNode.Parse(fragment.ValueJson)!;
                    info["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 540203, ["cc"] = 1, ["br"] = 0 });
                    fragment.ValueJson = info.ToJsonString();
                    // The client permits a locked selection after its existing confirmation.
                    account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = cardSerial, ItemId = cardId,
                        ItemType = ComicCardService.ItemType, Quantity = 1, DetailsJson = "{\"wear\":0,\"lockYN\":1}" });
                    return new GameMasterMutation<bool>(true, "");
                });

                var before = await Send(client, token, key, "GetCollectionInfo?");
                Assert.Empty(before["collectionInfo"]!["cList"]!.AsArray());
                var first = await Send(client, token, key, $"StartCinematicBattle?stageID={stage}&cKey=no-collection");
                var miss = await Send(client, token, key, $"FinishCinematicBattle?finishType=1&gameKey={first["gameKey"]}&bScore=0");
                Assert.Null(miss["collectionReward"]);

                roll = 9;
                var second = await Send(client, token, key, $"StartCinematicBattle?stageID={stage}&cKey=collection");
                finishRequest = $"FinishCinematicBattle?finishType=1&gameKey={second["gameKey"]}&bScore=0";
                savedDrop = await Send(client, token, key, finishRequest);
                Assert.Equal(uru, (int)Assert.Single(savedDrop["collectionReward"]!.AsArray())!["cID"]!);
                Assert.Equal(1, (int)Assert.Single(savedDrop["rCList"]!.AsArray())!["qty"]!);
                Assert.Equal(1, (int)Assert.Single(savedDrop["rCPList"]!.AsArray())!["point"]!);
                Assert.True(JsonNode.DeepEquals(savedDrop, await Send(client, token, key, finishRequest)));

                var gm = server.Services.GetRequiredService<GameMasterService>();
                await gm.AdjustItemAsync(1, 1110001, 9000);
                await gm.AdjustItemAsync(1, 1120001, 225);
                var inventory = (await gm.ReadAccountAsync(1))!.Items;
                var crystals = inventory.Where(row => row.ItemId == 1110001).MaxBy(row => row.Quantity)!;
                var debris = inventory.Where(row => row.ItemId == 1120001).MaxBy(row => row.Quantity)!;
                conversionRequest = ConvertRequest(microphone, 15, crystals.InstanceId, 9000);
                savedConversion = await Send(client, token, key, conversionRequest);
                Assert.Equal(15, (int)savedConversion["convertResult"]!["qty"]!);
                Assert.Equal(crystals.Quantity - 9000, (long)Assert.Single(savedConversion["updateItemList"]!.AsArray())!["qty"]!);
                await Send(client, token, key, ConvertRequest(10310001, 1, debris.InstanceId, 225));
                var convertedCard = await Send(client, token, key, ConvertRequest(blackVortexPiece, 1, cardSerial, 1));
                Assert.Equal(0, (long)Assert.Single(convertedCard["updateItemList"]!.AsArray())!["qty"]!);
                Assert.DoesNotContain((await gm.ReadAccountAsync(1))!.Items, row => row.InstanceId == cardSerial);
                savedClaim = await Send(client, token, key, rewardRequest);
                Assert.Equal(10310100, (int)Assert.Single(savedClaim["collectionInfo"]!["cRList"]!.AsArray())!);
                Assert.Equal(1020005, (int)Assert.Single(savedClaim["attachedItemList"]!.AsArray())!["value"]!);
                Assert.Equal(16, (int)Assert.Single(savedClaim["collectionInfo"]!["cPList"]!.AsArray(),
                    row => (int?)row?["cGID"] == group)!["point"]!);

                await gm.AdjustItemAsync(1, 31000606, 15);
                var uruMaterials = (await gm.ReadAccountAsync(1))!.Items.Where(row => row.ItemId == 31000606).MaxBy(row => row.Quantity)!;
                await Send(client, token, key, ConvertRequest(10190001, 5, uruMaterials.InstanceId, 15));
                var ability = await Send(client, token, key, "GetCollectionReward?rewardID=10190100&cKey=collection-ability");
                Assert.Contains(ability["collectionInfo"]!["cRList"]!.AsArray(), id => (int?)id == 10190100);
                Assert.Empty(ability["attachedItemList"]!.AsArray());

                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var another = await admin.CreateAsync("Separate collection");
                await admin.SelectAsync(another);
                var other = await admin.OpenSelectedGameSessionAsync();
                var empty = await Send(client, other.Binding.Token, other.PacketKey, "GetCollectionInfo?");
                Assert.Empty(empty["collectionInfo"]!["cList"]!.AsArray());
                Assert.Empty(empty["collectionInfo"]!["cRList"]!.AsArray());
            }

            await using var restarted = new WarServer(directory, _ => 0, clock);
            using var resumed = restarted.CreateClient();
            Assert.True(JsonNode.DeepEquals(savedDrop, await Send(resumed, token, key, finishRequest)));
            Assert.True(JsonNode.DeepEquals(savedConversion, await Send(resumed, token, key, conversionRequest)));
            Assert.True(JsonNode.DeepEquals(savedClaim, await Send(resumed, token, key, rewardRequest)));
            var login = await Send(resumed, token, key, "Login?");
            var sync = await Send(resumed, token, key, "SyncData?");
            var info = await Send(resumed, token, key, "GetCollectionInfo?");
            Assert.Contains(cardId.ToString(), ((string)login[ComicCardService.CollectionField]!["CList"]!).Split(','));
            Assert.True(JsonNode.DeepEquals(login["cRList"], info["collectionInfo"]!["cRList"]));
            Assert.Contains(login["cRList"]!.AsArray(), id => (int?)id == 10190100);
            Assert.True(JsonNode.DeepEquals(sync["cPList"], info["collectionInfo"]!["cPList"]));
            Assert.True(JsonNode.DeepEquals(sync["cList"], info["collectionInfo"]!["cList"]));
            Assert.Equal(1, (int)Assert.Single(info["collectionInfo"]!["cList"]!.AsArray(), row => (int?)row?["cID"] == uru)!["qty"]!);
            Assert.Equal(15, (int)Assert.Single(info["collectionInfo"]!["cList"]!.AsArray(), row => (int?)row?["cID"] == microphone)!["qty"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static string ConvertRequest(int id, int quantity, long serial, int used)
        {
            var material = Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes($"{serial}-{used}")));
            return $"ConvertCollection?collectionID={id}&convertQty={quantity}&material={material}&cKey=convert-{id}";
        }
    }
}
