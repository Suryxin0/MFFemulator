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

public sealed class HeroGrowthWebTests
{
    private static string B64(string value) => Convert.ToBase64String(Encoding.ASCII.GetBytes(value));

    [Fact]
    public async Task EncryptedGrowthShapesAndFreshLoginKeepTheWholeModuleAcrossHostRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-hero-growth-web", Guid.NewGuid().ToString("N"));
        string token, key;
        JsonObject ranked, mastered;
        try
        {
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                await admin.CreateAsync("Growth module HTTP");
                var session = await admin.OpenSelectedSessionAsync();
                await admin.ExecuteAsync<JsonObject>(session, (account, _) =>
                {
                    account.Balances.Single(x => x.Resource == "gcoin").Amount = 2000000;
                    var stoneType = server.Services.GetRequiredService<HeroGrowthContent>().Masteries["13:1"].MaterialType;
                    foreach (var item in new[] { (200L, 1000013, 100, 100L), (201L, 1020004, stoneType, 100L), (202L, 3005, 302, 100L) })
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = item.Item1,
                            ItemId = item.Item2, ItemType = item.Item3, Quantity = item.Item4,
                            DetailsJson = "{\"lockYN\":0,\"extension\":null}" });
                    return new JsonObject();
                });
                (token, key) = await PreLogin(client);
                var shapes = JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "hero-growth-shapes.json")))!;
                var summon = await Send(client, "UseItem?itemType=100&isn=200&heroGroupID=13&cKey=summon", token, key);
                Shape(summon, shapes["responseFieldNames"]!);
                await Send(client, "ChangeDeck?heroID=1091000326,1001301,1041000726,0,0,0,0,0,0,0,0,0,0,0,0&curDeck=1&startIdx=0,0,0,0,0&cKey=team", token, key);
                var rates = await Send(client, "GetHeroExpBounsRateList?", token, key);
                Assert.Equal(0, (int)rates["desc"]!["heroExpBonusRate"]!);
                var chips = await Send(client, $"UseItem?itemType=302&type=1&cnt=100&data={B64("13-202-100")}&cKey=chips", token, key);
                Shape(chips, shapes["chipFields"]!);
                Assert.Equal(40, (int)chips["desc"]!["hero"]![0]!["lv"]!);
                await Send(client, $"EnhanceSkill?heroID=1001301&heroGroupID=13&skillIDs={B64("100130101-100130102")}&cKey=skill", token, key);
                ranked = await Send(client, $"EvolveHeroMulti?heroID=1001301&heroGroupID=13&targetGrade=3&materialISNList={B64("200")}&cKey=rank", token, key);
                Shape(ranked, shapes["EvolveHeroMultiFields"]!);
                Assert.Equal("100130102,100130201,100130301", (string)ranked["desc"]!["skill"]!);
                mastered = await Send(client, "AwakenHeroMulti?heroGroupID=13&targetAwakeLv=3&heroMapISN=0&artefactISN=201&cKey=mastery", token, key);
                Shape(mastered, shapes["AwakenHeroMultiFields"]!);
                Assert.Equal(10, (long)mastered["desc"]!["aQty"]!);
                Assert.Equal(1815000, (long)mastered["desc"]!["coin"]!);
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var persisted = await Send(client, "Login?", token, key, true);
                (token, key) = await PreLogin(client);
                var fresh = await Send(client, "Login?", token, key, true);
                foreach (var login in new[] { persisted, fresh })
                {
                    var hero = Assert.Single(login["desc"]!["heroList"]!.AsArray(), x => (long)x!["id"]! == 1001303);
                    Assert.Equal(40, (int)hero!["lv"]!);
                    Assert.Equal(3, (int)hero["aLv"]!);
                    Assert.Equal(45, (int)hero["mLv"]!);
                    Assert.Equal(1815000, (long)login["desc"]!["ugi"]!["gcoin"]!);
                    Assert.Equal(7875, (long)login["desc"]!["aro"]!["agge"]!);
                    Assert.Contains(login["desc"]!["accountInfo"]!["heroID"]!.AsArray(), x => (long)x! == 1001303);
                    Assert.DoesNotContain(login["desc"]!["inventory"]!.AsArray(), x => (long)x!["isn"]! == 202);
                }
                var login2 = await Send(client, "Login2?", token, key, true);
                Assert.Equal(7875, (long)login2["desc"]!["aro"]!["agge"]!);
                var oldRank = await Send(client, $"EvolveHeroMulti?heroID=1001301&heroGroupID=13&targetGrade=3&materialISNList={B64("200")}&cKey=refreshed", token, key);
                Assert.True(JsonNode.DeepEquals(ranked, oldRank));
                var oldMastery = await Send(client, "AwakenHeroMulti?heroGroupID=13&targetAwakeLv=3&heroMapISN=0&artefactISN=201&cKey=another", token, key);
                Assert.True(JsonNode.DeepEquals(mastered, oldMastery));
                var again = await Send(client, "Login?", token, key, true);
                Assert.Equal(1815000, (long)again["desc"]!["ugi"]!["gcoin"]!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ProductionStoryDependencyWritesLowLevelExperienceAndEquipment()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-story-growth-web", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = new Server(directory);
            using var client = server.CreateClient();
            var admin = server.Services.GetRequiredService<AccountAdministration>();
            await admin.CreateAsync("Story EXP HTTP");
            var session = await admin.OpenSelectedSessionAsync();
            await admin.ExecuteAsync<JsonObject>(session, (account, _) =>
            {
                account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 99, ItemId = 1000013,
                    ItemType = 100, Quantity = 5, DetailsJson = "{}" });
                return new JsonObject();
            });
            var (token, key) = await PreLogin(client);
            await Send(client, "UseItem?itemType=100&isn=99&heroGroupID=13&cKey=summon", token, key);
            var start = await Send(client, $"StartStory?stageID=490101&heroes={B64("3,13,7")}&cKey=story", token, key);
            var finish = await Send(client, $"FinishStory?stageID=490101&gameKey={start["desc"]!["gameKey"]}&finished=1&aliveCnt=3", token, key);
            var hero = Assert.Single(finish["desc"]!["Hero"]!.AsArray(), x => (int)x!["gid"]! == 13);
            Assert.Equal(5, (int)hero!["lv"]!);
            Assert.Equal(750, (long)hero["exp"]!);
            Assert.Equal(100130102, (int)hero["equipments"]![0]!["id"]!);
            var login = await Send(client, "Login?", token, key, true);
            var saved = Assert.Single(login["desc"]!["heroList"]!.AsArray(), x => (int)x!["gid"]! == 13);
            Assert.Equal(5, (int)saved!["lv"]!);
            Assert.Equal(750, (long)saved["exp"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void Shape(JsonObject response, JsonNode fields) => Assert.Equal(
        fields.AsArray().Select(x => (string)x!).Order(), response["desc"]!.AsObject().Select(x => x.Key).Order());

    private static async Task<(string Token, string Key)> PreLogin(HttpClient client)
    {
        using var response = await client.PostAsync("/NM/PreLogin", new StringContent(""));
        response.EnsureSuccessStatusCode();
        var desc = JsonNode.Parse(new MffPacketCodec().ReadResponse(await response.Content.ReadAsByteArrayAsync(), null, false))!["desc"]!;
        var sess = (string)desc["sessID"]!;
        return (sess[..^8], sess[^8..] + ((string)desc["cID"]!)[^8..]);
    }

    private static async Task<JsonObject> Send(HttpClient client, string text, string token, string key, bool compressed = false)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(text, key, token)), "bin");
        using var response = await client.PostAsync("/NM/FF", form);
        response.EnsureSuccessStatusCode();
        var result = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), key, compressed))!.AsObject();
        Assert.Equal(0, (int)result["err"]!);
        return result;
    }

    private sealed class Server(string directory) : WebApplicationFactory<Program>
    { protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", directory); }
}
