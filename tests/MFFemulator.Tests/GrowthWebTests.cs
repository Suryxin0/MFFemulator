using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed class GrowthWebTests
{
    [Fact]
    public async Task EncryptedChapterAndSkillFlowSurvivesRestartAndMatchesRealResponseShape()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-growth-web", Guid.NewGuid().ToString("N"));
        var codec = new MffPacketCodec();
        string token, key;
        try
        {
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                await server.Services.GetRequiredService<IAccountAdministration>().CreateAsync("Growth HTTP");
                using var prelogin = await client.PostAsync("/NM/PreLogin", new StringContent(""));
                prelogin.EnsureSuccessStatusCode();
                var desc = JsonNode.Parse(codec.ReadResponse(await prelogin.Content.ReadAsByteArrayAsync(), null, false))!["desc"]!;
                var sess = desc["sessID"]!.GetValue<string>();
                token = sess[..^8]; key = sess[^8..] + desc["cID"]!.GetValue<string>()[^8..];
                foreach (var stage in new[] { 490101, 490102, 490103 })
                {
                    await Send(client, "GetStoryInfo?", key, token);
                    await Send(client, "SyncData?", key, token);
                    await Send(client, "ChangeDeck?heroID=1091000326,1061000126,1041000726,0,0,0,0,0,0,0,0,0,0,0,0&curDeck=1&startIdx=0,0,0,0,0&cKey=chapter", key, token);
                    var began = await Send(client, $"StartStory?stageID={stage}&heroes=MywxLDc=&cKey=growth-{stage}", key, token);
                    var gameKey = began["desc"]!["gameKey"]!.ToString();
                    await Send(client, $"FinishStory?stageID={stage}&gameKey={gameKey}&finished=1&aliveCnt=3", key, token);
                }
                await Send(client, "ViewEnhancedHeroRank?hgi=1&hi=1061000126", key, token);
                var upgraded = await Send(client, "EnhanceSkill?heroID=1061000126&heroGroupID=1&skillIDs=MTAwMDEzNTAxLTEwMDAxMzUwMg==&cKey=skill-http", key, token);
                using var evidence = JsonDocument.Parse(File.ReadAllBytes(
                    Path.Combine(AppContext.BaseDirectory, "Fixtures", "enhance-skill-shape.json")));
                Assert.Equal(evidence.RootElement.GetProperty("responseFieldNames").EnumerateArray().Select(x => x.GetString()).Order(),
                    upgraded["desc"]!.AsObject().Select(x => x.Key).Order());
                Assert.Equal(125000, (long)upgraded["desc"]!["coin"]!);
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var login = await Send(client, "Login?", key, token, true);
                Assert.Equal(125000, (long)login["desc"]!["ugi"]!["gcoin"]!);
                Assert.Equal(328, (int)login["desc"]!["accountInfo"]!["e"]!);
                Assert.Equal(3, login["desc"]!["stagePlayInfo"]!["stageClearInfo"]!.AsArray().Count);
                var hero = Assert.Single(login["desc"]!["heroList"]!.AsArray(), x => (long)x!["id"]! == 1061000126);
                Assert.Equal(100013502, (int)hero!["skill"]![0]!);
                var replay = await Send(client, "EnhanceSkill?heroID=1061000126&heroGroupID=1&skillIDs=MTAwMDEzNTAxLTEwMDAxMzUwMg==&cKey=new-session-key", key, token);
                Assert.Equal(125000, (long)replay["desc"]!["coin"]!);
                var state = await Send(client, "GetStoryInfo?", key, token);
                Assert.Equal(490201, (int)state["desc"]!["themeInfo"]![0]!["normalInfo"]!["stageID"]!);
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
