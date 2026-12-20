using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed class RewardConfigurationWebTests
{
    private const string Pool = "item:13515";
    private const int FirstItem = 503008201;
    private const int SecondItem = 503000101;
    private const string Route = "/Rewards?pool=item%3A13515";

    [Fact]
    public async Task SavedWeightsActivateOnRestartAndLeaveResolvedMailAndReceiptsIntact()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-reward-config", Guid.NewGuid().ToString("N"));
        try
        {
            int[] defaults;
            await using (var server = new TestServer(directory))
            using (var client = server.CreateClient(new() { AllowAutoRedirect = false }))
            {
                var store = server.Services.GetRequiredService<RewardConfiguration>();
                var pool = store.Find(Pool)!;
                defaults = pool.Active.ToArray();
                var initial = await client.GetStringAsync(Route);
                Assert.Contains("item:13515", initial);
                Assert.Contains("默认概率", initial);
                using var invalid = await Post(client, initial, "Save", new int[defaults.Length]);
                Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
                Assert.Contains("总和须等于", WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync()));
                Assert.False(File.Exists(Path.Combine(directory, RewardConfiguration.FileName)));

                using var saved = await Post(client, initial, "Save", Weights(pool, FirstItem));
                Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
                Assert.Equal(defaults, store.Find(Pool)!.Active);
                Assert.True(store.Find(Pool)!.Pending);
                using var stale = await Post(client, initial, "Save", Weights(pool, SecondItem));
                Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
                Assert.Contains("已有其他修改", WebUtility.HtmlDecode(await stale.Content.ReadAsStringAsync()));
                Assert.Contains("重启服务后生效", await client.GetStringAsync(Route));
            }

            AccountSession session;
            long opened;
            long unopened;
            await using (var server = new TestServer(directory))
            using (var client = server.CreateClient(new() { AllowAutoRedirect = false }))
            {
                var service = server.Services.GetRequiredService<RewardConfiguration>();
                Assert.Equal(Weights(service.Find(Pool)!, FirstItem), service.Find(Pool)!.Active);
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                var id = await accounts.CreateAsync("Reward config");
                await accounts.SelectAsync(id);
                session = await accounts.OpenSelectedSessionAsync();
                var delivery = server.Services.GetRequiredService<GameMasterDelivery>();
                Assert.Equal(GrantRoute.Supply, await delivery.GrantAsync(id, session.Generation, 13515, 2));
                var account = await accounts.LoadGameAccountAsync(session);
                var list = MailboxService.List(account!, server.Services.GetRequiredService<TimeProvider>().GetUtcNow().ToUnixTimeSeconds());
                opened = (long)list[0]!["no"]!;
                unopened = (long)list[1]!["no"]!;
                Assert.Equal(FirstItem, await Open(server, session, opened));

                using var save = await Post(client, await client.GetStringAsync(Route), "Save", Weights(service.Find(Pool)!, SecondItem));
                Assert.Equal(HttpStatusCode.Redirect, save.StatusCode);
            }

            await using (var server = new TestServer(directory))
            using (var client = server.CreateClient(new() { AllowAutoRedirect = false }))
            {
                var store = server.Services.GetRequiredService<RewardConfiguration>();
                Assert.Equal(FirstItem, await Open(server, session, opened));
                Assert.Equal(SecondItem, await Open(server, session, unopened));
                using var restore = await Post(client, await client.GetStringAsync(Route), "Restore");
                Assert.Equal(HttpStatusCode.Redirect, restore.StatusCode);
                Assert.Equal(defaults, store.Find(Pool)!.Saved);
                Assert.True(store.Find(Pool)!.Pending);
            }

            await using var restored = new TestServer(directory);
            var final = restored.Services.GetRequiredService<RewardConfiguration>().Find(Pool)!;
            Assert.Equal(defaults, final.Active);
            Assert.False(final.ActiveOverride);
            Assert.False(final.Pending);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task WideDispatchPoolAndIndependentDropsKeepTheirDistinctValidation()
    {
        const string dispatch = "dispatch-store:15";
        var directory = Path.Combine(Path.GetTempPath(), "mff-reward-rules", Guid.NewGuid().ToString("N"));
        try
        {
            string storyKey;
            int stageId;
            int[] expected;
            await using (var server = new TestServer(directory))
            using (var client = server.CreateClient(new() { AllowAutoRedirect = false }))
            {
                var store = server.Services.GetRequiredService<RewardConfiguration>();
                var plan = store.Find(dispatch)!;
                Assert.True(plan.Pool.Default.Count > 1024);
                var changed = plan.Saved.ToArray();
                changed[0]++;
                changed[1]--;
                var form = await client.GetStringAsync($"/Rewards?pool={dispatch}");
                using var post = await Post(client, form, "Save", changed, dispatch);
                Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
                Assert.Equal(changed, store.Find(dispatch)!.Saved);

                var storyDefinition = store.Definitions().First(pool => pool.Key.StartsWith("story-clear:", StringComparison.Ordinal));
                var story = store.Find(storyDefinition.Key)!;
                storyKey = story.Pool.Key;
                stageId = story.Pool.Id;
                Assert.True(story.Pool.Independent);
                Assert.Contains(1_000_000, story.Active);
                expected = story.Active.Select(_ => 0).ToArray();
                Assert.Null(store.Update(storyKey, story.EditVersion, expected));
                Assert.True(store.Find(storyKey)!.Pending);
                var puzzle = store.Find("story-piece-chance:1")!;
                Assert.Equal(new[] { 25, 50, 75, 100 }, puzzle.Active);
                Assert.Null(store.Update(puzzle.Pool.Key, puzzle.EditVersion, [30, 55, 80, 100]));
                Assert.Contains(store.Definitions(), pool => pool.Key.StartsWith("story-piece-material-", StringComparison.Ordinal));
            }

            await using var restarted = new TestServer(directory);
            var campaign = restarted.Services.GetRequiredService<StoryContent>();
            Assert.Equal(expected, campaign.Stages.Single(stage => stage.StageId == stageId).ClearRewards.Select(row => row.Probability));
            var war = restarted.Services.GetRequiredService<WarContent>();
            Assert.Equal(30, war.StoryPieceChance(0));
            Assert.Equal(80, war.StoryPieceChance(2));
            var storeView = restarted.Services.GetRequiredService<RewardConfiguration>().Find(dispatch)!;
            Assert.Equal(storeView.Active, war.StoreGoods[(15, false)].Select(row => row.Weight));
            Assert.False(restarted.Services.GetRequiredService<RewardConfiguration>().Find(storyKey)!.Pending);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void EqualDefaultsUseExactUnitsAndCanBeOverriddenAndRestored()
    {
        const string key = "equal-test:1";
        var directory = Path.Combine(Path.GetTempPath(), "mff-reward-equal", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var index = ItemIndexContent.Load(Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "item-index.json.gz"));
            var options = new ShopReward[] { new(100, FirstItem, 1), new(100, SecondItem, 1), new(100, FirstItem, 2) };
            var startup = new RewardConfiguration(directory, index);
            Assert.Equal([1, 1, 1], startup.ApplyEqualDraw("equal-test", "本地等权", 1, options).Select(row => row.Weight));
            startup.Seal();
            var view = startup.Find(key)!;
            Assert.True(view.Pool.EqualDefault);
            Assert.NotNull(startup.Update(key, view.EditVersion, [1, 1, 1]));
            Assert.Null(startup.Update(key, view.EditVersion, [0, 1_000_000, 0]));
            Assert.False(startup.Find(key)!.ActiveOverride);
            Assert.True(startup.Find(key)!.Pending);

            var rejected = new RewardConfiguration(directory, index);
            Assert.Throws<InvalidDataException>(() => rejected.ApplyEqualDraw("equal-test", "本地等权", 1, [.. options.Reverse()]));

            var restarted = new RewardConfiguration(directory, index);
            Assert.Equal([0, 1_000_000, 0], restarted.ApplyEqualDraw("equal-test", "本地等权", 1, options)
                .Select(choice => choice.Weight));
            restarted.Seal();
            Assert.Null(restarted.Update(key, restarted.Find(key)!.EditVersion, null));

            var restored = new RewardConfiguration(directory, index);
            Assert.Equal([1, 1, 1], restored.ApplyEqualDraw("equal-test", "本地等权", 1, options).Select(row => row.Weight));
            restored.Seal();
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task<int> Open(TestServer server, AccountSession session, long mail)
    {
        var result = await server.Services.GetRequiredService<MailboxService>().ReceiveAsync(session, $"open-{mail}",
            new ReceiveMail(mail, null, 0), (_, claim, _) => new JsonObject { ["item"] = claim.SentReward?.Value },
            (_, _, _) => null, CancellationToken.None);
        Assert.NotNull(result);
        return (int)result["item"]!;
    }

    private static int[] Weights(RewardProbabilityView pool, int item) =>
        pool.Pool.Default.Select(row => row.Value == item ? 1_000_000 : 0).ToArray();

    private static Task<HttpResponseMessage> Post(HttpClient client, string form, string handler, int[]? weights = null,
        string pool = Pool)
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("pool", pool),
            new("editVersion", Input(form, "editVersion")),
            new("__RequestVerificationToken", Input(form, "__RequestVerificationToken")),
        };
        if (weights is not null)
            fields.AddRange(weights.Select(weight => new KeyValuePair<string, string>("weights", weight.ToString())));
        return client.PostAsync($"/Rewards?handler={handler}", new FormUrlEncodedContent(fields));
    }

    private static string Input(string form, string field)
    {
        var match = Regex.Match(form, $"name=\"{field}\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, field);
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private sealed class TestServer(string directory) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseSetting("MFF:DataDirectory", directory);
    }
}
