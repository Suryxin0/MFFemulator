using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed class StoryWebTests
{
    [Fact]
    public async Task EncryptedStoryRequestsPersistAcrossHostRestartAndReprojectThroughLogin()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-story-web", Guid.NewGuid().ToString("N"));
        var codec = new MffPacketCodec();
        string token, key, gameKey;
        long id;
        try
        {
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<IAccountAdministration>();
                id = await accounts.CreateAsync("Story HTTP");
                using var prelogin = await client.PostAsync("/NM/PreLogin", new StringContent(""));
                prelogin.EnsureSuccessStatusCode();
                var desc = JsonNode.Parse(codec.ReadResponse(await prelogin.Content.ReadAsByteArrayAsync(), null, false))!["desc"]!;
                var sess = desc["sessID"]!.GetValue<string>();
                token = sess[..^8];
                key = sess[^8..] + desc["cID"]!.GetValue<string>()[^8..];
                var info = await Send(client, "GetStoryInfo?", key, token);
                Assert.Equal(490101, (int)info["desc"]!["themeInfo"]![0]!["normalInfo"]!["stageID"]!);
                await Send(client, "SyncData?", key, token);
                // Real client saves the deck before StartStory. Omitting this
                // prerequisite previously hid the unsupported-operation popup.
                var changed = await Send(client, "ChangeDeck?heroID=1091000326,1061000126,1041000726,0,0,0,0,0,0,0,0,0,0,0,0&curDeck=1&startIdx=1,0,0,0,0&cKey=pre-story", key, token);
                Assert.Equal(1, (int)changed["desc"]!["curDeck"]!);
                using (var shape = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(
                    Path.Combine(AppContext.BaseDirectory, "Fixtures", "change-deck-shape.json"))))
                {
                    Assert.Equal(shape.RootElement.GetProperty("responseFieldNames").EnumerateArray()
                            .Select(x => x.GetString()).Order(),
                        changed["desc"]!.AsObject().Select(x => x.Key).Order());
                }
                var started = await Send(client, "StartStory?stageID=490101&heroes=MywxLDc=&cKey=web+first", key, token);
                gameKey = started["desc"]!["gameKey"]!.ToString();
                Assert.Equal(336, (int)started["desc"]!["ugi"]!["ge"]!);
                var finish = await Send(client, $"FinishStory?stageID=490101&gameKey={gameKey}&finished=1&aliveCnt=3", key, token);
                foreach (var field in new[] { "Hero", "attachedItemList", "updateItemList", "themeInfo", "ugi", "updatedAchievementList", "sagInfo" })
                    Assert.NotNull(finish["desc"]![field]);
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var info = await Send(client, "GetStoryInfo?", key, token);
                Assert.Equal(490102, (int)info["desc"]!["themeInfo"]![0]!["normalInfo"]!["stageID"]!);
                await Send(client, $"FinishStory?stageID=490101&gameKey={gameKey}&finished=1", key, token);
                var login = await Send(client, "Login?", key, token, true);
                Assert.Equal(25000, (int)login["desc"]!["ugi"]!["gcoin"]!);
                Assert.Equal(336, (int)login["desc"]!["accountInfo"]!["e"]!);
                Assert.Equal(1, (int)login["desc"]!["accountInfo"]!["curDeckNo"]!);
                Assert.Equal(1, (int)login["desc"]!["accountInfo"]!["startIdx"]![0]!);
                Assert.Equal(1091000326, (long)login["desc"]!["accountInfo"]!["heroID"]![0]!);
                var clear = Assert.Single(login["desc"]!["stagePlayInfo"]!["stageClearInfo"]!.AsArray());
                Assert.Equal(490101, (int)clear!["id"]!);
                Assert.Equal(1, (int)clear["cc"]!);
                Assert.Equal(3, (int)clear["br"]!);
                using (var evidence = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(
                    Path.Combine(AppContext.BaseDirectory, "Fixtures", "story-clear-progress.json"))))
                {
                    // Current STAGE 1-2 requires 490101, and IsStageClear reads cc>0.
                    var prerequisite = evidence.RootElement.GetProperty("requireClearStageId").GetInt32();
                    Assert.Contains(login["desc"]!["stagePlayInfo"]!["stageClearInfo"]!.AsArray(),
                        x => (int)x!["id"]! == prerequisite && (int)x["cc"]! > 0);
                }
                Assert.Equal(300, login["desc"]!["inventory"]!.AsArray().Single(x => (int)x!["id"]! == 10199001)!["qty"]!.GetValue<int>());
                await server.Services.GetRequiredService<IAccountAdministration>().ResetAsync(id);
                using var form = new MultipartFormDataContent();
                form.Add(new ByteArrayContent(codec.WriteRequest("GetStoryInfo?", key, token)), "bin");
                using var stale = await client.PostAsync("/NM/FF", form);
                Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        async Task<JsonObject> Send(HttpClient client, string text, string packetKey, string session, bool compressed = false)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(codec.WriteRequest(text, packetKey, session)), "bin");
            using var response = await client.PostAsync("/NM/FF", form);
            response.EnsureSuccessStatusCode();
            var result = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), packetKey, compressed))!.AsObject();
            Assert.Equal(0, (int)result["err"]!);
            return result;
        }
    }
    private sealed class Server(string directory) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", directory);
    }
}
