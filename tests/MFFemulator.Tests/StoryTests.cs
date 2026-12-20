using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using MFFemulator.Game.Teams;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MFFemulator.Tests;

public sealed class StoryTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "mff-story-tests", Guid.NewGuid().ToString("N"));
    private readonly FailureInterceptor failure = new();
    private ContextFactory contexts = null!;
    private AccountAdministration accounts = null!;
    private StoryService stories = null!;
    private long id;
    private AccountSession session = null!;
    private static string ContentPath(string name) => Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", name);
    private AccountAdministration Administration() => new(contexts,
        StarterTemplateLoader.Load(ContentPath("starter-template.json")), TimeProvider.System, Path.Combine(directory, "backups"));
    private StoryService Service(AccountAdministration store) => new(store,
        StoryContent.Load(ContentPath("story-content.json")), (_, max) => max - 1);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        contexts = new ContextFactory(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={Path.Combine(directory, "mff.db")};Pooling=False;Foreign Keys=True")
            .AddInterceptors(failure).Options);
        await using var db = contexts.CreateDbContext();
        await db.Database.MigrateAsync();
        db.ServerStates.Add(new ServerState());
        await db.SaveChangesAsync();
        accounts = Administration();
        stories = Service(accounts);
        id = await accounts.CreateAsync("Story A");
        session = await accounts.OpenSelectedSessionAsync();
    }

    private static Dictionary<string, string> Start(string key) => new()
    {
        ["stageID"] = "490101", ["heroes"] = "MywxLDc=", ["cKey"] = key
    };
    private TeamService Teams() => new(accounts, TeamContent.Load(ContentPath("team-response.json")));
    private SkillService Skills() => new(accounts, SkillContent.Load(ContentPath("skill-content.json")));
    private static Dictionary<string, string> Upgrade(int before, int after) => new()
    {
        ["heroID"] = "1061000126", ["heroGroupID"] = "1",
        ["skillIDs"] = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes($"{before}-{after}")),
        ["cKey"] = Guid.NewGuid().ToString("N"), ["uID"] = "99999999"
    };

    private sealed class ManualClock(long seconds) : TimeProvider
    {
        public long Seconds { get; set; } = seconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Seconds);
    }

    [Fact]
    public async Task OrdinaryStoryKeepsManualStartAtExactAndStaleBalance()
    {
        await accounts.ExecuteAsync(session, (a, _) =>
        {
            CurrencyChanges.Add(a, "ge", 4 - Balance(a, "ge"));
            return new JsonObject();
        });
        var first = await Call("StartStory", Start("exact"));
        Assert.Equal(0, (long)first["desc"]!["ugi"]!["ge"]!);
        Assert.True(JsonNode.DeepEquals(first, await Call("StartStory", Start("exact"))));
        await accounts.ExecuteAsync(session, (a, _) => { CurrencyChanges.Add(a, "ge", 3); return new JsonObject(); });
        var second = await Call("StartStory", Start("short"));
        Assert.Equal(-1, (long)second["desc"]!["ugi"]!["ge"]!);
        Assert.Equal(-1, Balance(await Stored(), "ge"));
    }

    [Fact]
    public async Task EnergyDeadlineSurvivesSpendingOfflineRetryRestartAndFullOverflow()
    {
        var clock = new ManualClock(1_798_000_000);
        var template = StarterTemplateLoader.Load(ContentPath("starter-template.json"));
        await using (var db = contexts.CreateDbContext())
            await db.Balances.Where(x => x.AccountId == id && x.Resource == "ge").ExecuteUpdateAsync(x => x.SetProperty(b => b.Amount, 15));
        accounts.Dispose();
        accounts = new(contexts, template, clock, Path.Combine(directory, "backups"));
        session = await accounts.OpenSelectedSessionAsync();
        stories = Service(accounts);
        var due = clock.Seconds + 300;
        Assert.Equal(15, Balance(await Stored(), "ge"));
        clock.Seconds += 299;
        var first = await Call("StartStory", Start("clock"));
        Assert.Equal(11, (long)first["desc"]!["ugi"]!["ge"]!);
        Assert.Equal(due, (long)first["desc"]!["ugi"]!["geCTime"]!);
        clock.Seconds++;
        Assert.Equal(12, Balance(await Stored(), "ge"));
        Assert.True(JsonNode.DeepEquals(first, await Call("StartStory", Start("clock"))));
        accounts.Dispose();
        clock.Seconds += 605;
        accounts = new(contexts, template, clock, Path.Combine(directory, "backups"));
        session = await accounts.OpenSelectedSessionAsync();
        stories = Service(accounts);
        Assert.Equal(14, Balance(await Stored(), "ge"));
        Assert.Equal(due + 900, (long)CurrencyChanges.Project(await Stored())["geCTime"]!);
        clock.Seconds += 86400;
        Assert.Equal(40, Balance(await Stored(), "ge"));
        await accounts.ExecuteAsync(session, (a, _) => { CurrencyChanges.Add(a, "ge", 2); return new JsonObject(); });
        clock.Seconds += 3600;
        Assert.Equal(42, Balance(await Stored(), "ge"));
        var spend = await Call("StartStory", Start("after-overflow"));
        Assert.Equal(38, (long)spend["desc"]!["ugi"]!["ge"]!);
        Assert.Equal(clock.Seconds + 300, (long)spend["desc"]!["ugi"]!["geCTime"]!);
        clock.Seconds += 300;
        Assert.Equal(39, Balance(await Stored(), "ge"));
    }

    [Fact]
    public async Task StoryRewardBeyond999KeepsTheSelectedStackAndReplaysWithoutExtraGrant()
    {
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            account.Items.Add(new AccountItem { AccountId = id, InstanceId = 900001,
                ItemId = 3001, ItemType = 302, Quantity = 999, DetailsJson = "{\"lockYN\":0,\"extra\":null}" });
            return new JsonObject();
        });
        var current = StoryContent.Load(ContentPath("story-content.json"));
        var service = new StoryService(accounts, current with
        {
            Stages = current.Stages.Select(stage => stage.StageId == 490101 ? stage with
            {
                FirstRewards = [],
                ClearRewards = [new StoryReward(100, 3001, 5, 5, 1000000, 302, 999)]
            } : stage).ToArray()
        }, (_, max) => max - 1);
        var started = Assert.IsType<JsonObject>(await service.HandleAsync(session, "StartStory", Start("unlimited")));
        var request = Finish(started);
        var result = Assert.IsType<JsonObject>(await service.HandleAsync(session, "FinishStory", request));
        var update = Assert.Single(result["desc"]!["updateItemList"]!.AsArray());
        Assert.Equal(900001, (long)update!["isn"]!);
        Assert.Equal(1004, (long)update["qty"]!);
        Assert.True(JsonNode.DeepEquals(result, await service.HandleAsync(session, "FinishStory", request)));
        using var reopened = Administration();
        var stored = Assert.IsType<Account>(await reopened.LoadGameAccountAsync(session));
        var item = Assert.Single(stored.Items, x => x.ItemId == 3001);
        Assert.Equal(900001, item.InstanceId);
        Assert.Equal(1004, item.Quantity);
        Assert.Equal("{\"lockYN\":0,\"extra\":null}", item.DetailsJson);
    }

    [Fact]
    public async Task FirstChapterRewardsFundSkillsAndRetriesDoNotRollbackLaterGrowth()
    {
        foreach (var stage in new[] { 490101, 490102, 490103 })
        {
            var start = Start($"chapter-{stage}"); start["stageID"] = stage.ToString();
            var began = await Call("StartStory", start);
            var finish = Finish(began); finish["stageID"] = stage.ToString();
            await Call("FinishStory", finish);
            await Call("FinishStory", finish);
        }
        var completed = await Stored();
        Assert.Equal(175000, Balance(completed, "gcoin"));
        Assert.Equal(328, Balance(completed, "ge"));
        var progress = JsonNode.Parse(completed.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson)!;
        Assert.Equal(new[] { 490101, 490102, 490103 }, progress["stageClearInfo"]!.AsArray().Select(x => (int)x!["id"]!));
        Assert.All(progress["stageClearInfo"]!.AsArray(), x => Assert.Equal(1, (int)x!["cc"]!));
        var skills = Skills();
        var request = Upgrade(100013501, 100013502);
        var first = Assert.IsType<JsonObject>(await skills.EnhanceAsync(session, request));
        Assert.Equal(125000, (long)first["desc"]!["coin"]!);
        Assert.Equal(125000, (long)first["desc"]!["ugi"]!["gcoin"]!);
        Assert.Contains(first["desc"]!["skill"]!.AsArray(), x => (int)x! == 100013502);
        var repeated = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => skills.EnhanceAsync(session, Upgrade(100013501, 100013502))));
        Assert.All(repeated, x => Assert.True(JsonNode.DeepEquals(first, x)));
        await skills.EnhanceAsync(session, Upgrade(100013901, 100013902));
        Assert.True(JsonNode.DeepEquals(first, await skills.EnhanceAsync(session, request)));
        using var reopened = Administration();
        var saved = Assert.IsType<Account>(await reopened.LoadGameAccountAsync(session));
        Assert.Equal(75000, Balance(saved, "gcoin"));
        Assert.Equal(328, Balance(saved, "ge"));
        Assert.Equal(completed.Items.Select(x => (x.InstanceId, x.Quantity)).Order(),
            saved.Items.Select(x => (x.InstanceId, x.Quantity)).Order());
        var details = JsonNode.Parse(saved.Characters.Single(x => x.CharacterId == 1061000126).DetailsJson)!;
        Assert.Equal(100013502, (int)details["skill"]![0]!);
        Assert.Equal(100013902, (int)details["skill"]![1]!);
        Assert.Equal(100014401, (int)details["skill"]![2]!);
    }

    [Fact]
    public async Task SkillTransactionRollsBackAndResetRemovesOnlyItsGrowthAndReceipts()
    {
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 200000;
            return new JsonObject();
        });
        var before = await Stored();
        failure.FailNext = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Skills().EnhanceAsync(session, Upgrade(100013501, 100013502)));
        var rolledBack = await Stored();
        Assert.Equal(200000, Balance(rolledBack, "gcoin"));
        Assert.Equal(before.Characters.Single(x => x.CharacterId == 1061000126).DetailsJson,
            rolledBack.Characters.Single(x => x.CharacterId == 1061000126).DetailsJson);
        Assert.DoesNotContain(rolledBack.Progress, x => x.Name == "skillReceipts");
        var b = await accounts.CreateAsync("Growth B");
        await accounts.SelectAsync(b);
        var bSession = await accounts.OpenSelectedSessionAsync();
        Assert.NotNull(await Skills().EnhanceAsync(session, Upgrade(100013501, 100013502)));
        Assert.Equal(150000, Balance(await Stored(), "gcoin"));
        Assert.Equal(0, Balance(await Stored(bSession), "gcoin"));
        Assert.DoesNotContain((await Stored(bSession)).Progress, x => x.Name == "skillReceipts");
        await accounts.ResetAsync(id);
        Assert.Null(await Skills().EnhanceAsync(session, Upgrade(100013501, 100013502)));
        await accounts.SelectAsync(id);
        var fresh = await accounts.OpenSelectedSessionAsync();
        var reset = await Stored(fresh);
        Assert.Equal(0, Balance(reset, "gcoin"));
        Assert.DoesNotContain(reset.Progress, x => x.Name == "skillReceipts");
        Assert.Equal(100013501, (int)JsonNode.Parse(reset.Characters.Single(x => x.CharacterId == 1061000126).DetailsJson)!["skill"]![0]!);
        Assert.NotNull(await accounts.ResolveSessionAsync(bSession.Token));
    }

    [Fact]
    public async Task OrdinarySkillSequentialCostsFollowCurrentTableAndOldReceiptDoesNotRevertLevelThree()
    {
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 500000;
            return new JsonObject();
        });
        var first = await Skills().EnhanceAsync(session, Upgrade(100013501, 100013502));
        var next = Assert.IsType<JsonObject>(await Skills().EnhanceAsync(session, Upgrade(100013502, 100013503)));
        Assert.Equal(320000, (long)next["desc"]!["coin"]!);
        Assert.True(JsonNode.DeepEquals(first, await Skills().EnhanceAsync(session, Upgrade(100013501, 100013502))));
        var saved = await Stored();
        Assert.Equal(320000, Balance(saved, "gcoin"));
        Assert.Equal(100013503, (int)JsonNode.Parse(saved.Characters.Single(x => x.CharacterId == 1061000126).DetailsJson)!["skill"]![0]!);
    }
    private static Dictionary<string, string> Deck(string key, int deck = 2, string indexes = "0,1,0,0,0") => new()
    {
        ["heroID"] = "1091000326,1061000126,1041000726,1041000726,1091000326,0,0,0,0,0,0,0,0,0,0",
        ["curDeck"] = deck.ToString(), ["startIdx"] = indexes, ["cKey"] = key,
        ["uID"] = "999999999" // Session binding owns the account, as with Login/Story.
    };

    [Fact]
    public async Task CrossSessionIdenticalStoryStartCurrentlyReplaysButNewKeyStartsAnotherRun()
    {
        var first = await Call("StartStory", Start("12.345"));
        var resumed = await accounts.OpenSelectedSessionAsync();
        Assert.NotEqual(session.Token, resumed.Token);
        var apparentReplay = await stories.HandleAsync(resumed, "StartStory", Start("12.345"));
        Assert.True(JsonNode.DeepEquals(first, apparentReplay));
        var next = Assert.IsType<JsonObject>(await stories.HandleAsync(resumed, "StartStory", Start("12.346")));
        Assert.NotEqual((int)first["desc"]!["gameKey"]!, (int)next["desc"]!["gameKey"]!);
        await using var db = contexts.CreateDbContext();
        Assert.Equal(2, await db.StoryStarts.CountAsync());
        Assert.Equal(2, await db.StoryRuns.CountAsync());
    }

    [Fact]
    public async Task FinishingStoryWritesTheProvenClearWithoutStoringUnrelatedLegacyDefaults()
    {
        await using (var db = contexts.CreateDbContext())
            await db.Progress.Where(x => x.AccountId == id && new[] { "stagePlayInfo", "aro", "cardContents" }.Contains(x.Name)).ExecuteDeleteAsync();

        var start = await Call("StartStory", Start("partial"));
        await using (var db = contexts.CreateDbContext())
            Assert.False(await db.Progress.AnyAsync(x => x.AccountId == id && x.Name == "stagePlayInfo"));
        await Call("FinishStory", Finish(start));
        await using var after = contexts.CreateDbContext();
        var saved = await after.Progress.Where(x => x.AccountId == id).ToDictionaryAsync(x => x.Name, x => x.ValueJson);
        Assert.False(saved.ContainsKey("aro"));
        Assert.False(saved.ContainsKey("cardContents"));
        var stage = JsonNode.Parse(saved["stagePlayInfo"])!.AsObject();
        Assert.Equal(new[] { "stageClearInfo" }, stage.Select(x => x.Key));
        var clear = Assert.Single(stage["stageClearInfo"]!.AsArray());
        Assert.Equal(490101, (int)clear!["id"]!);
        Assert.Equal(1, (int)clear["cc"]!);
    }

    [Fact]
    public async Task DeckSavePersistsFieldsWithoutCostsAndDelayedReplayCannotUndoNewerChoice()
    {
        var before = await Stored();
        var teams = Teams();
        var first = Assert.IsType<JsonObject>(await teams.ChangeDeckAsync(session, Deck("first")));
        Assert.Equal(2, (int)first["desc"]!["curDeck"]!);
        var repeated = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => teams.ChangeDeckAsync(session, Deck("first"))));
        Assert.All(repeated, x => Assert.True(JsonNode.DeepEquals(first, x)));
        await teams.ChangeDeckAsync(session, Deck("next", 1, "2,0,0,0,0"));
        Assert.True(JsonNode.DeepEquals(first, await teams.ChangeDeckAsync(session, Deck("first"))));
        using var reopened = Administration();
        var stored = Assert.IsType<Account>(await reopened.LoadGameAccountAsync(session));
        var profile = JsonNode.Parse(stored.Progress.Single(x => x.Name == "accountInfo").ValueJson)!;
        Assert.Equal(1, (int)profile["curDeckNo"]!);
        Assert.Equal(2, (int)profile["startIdx"]![0]!);
        Assert.Equal(15, profile["heroID"]!.AsArray().Count);
        Assert.Equal(before.Balances.Select(x => (x.Resource, x.Amount)).Order(),
            stored.Balances.Select(x => (x.Resource, x.Amount)).Order());
        Assert.Equal(before.Items.Select(x => (x.InstanceId, x.Quantity)).Order(),
            stored.Items.Select(x => (x.InstanceId, x.Quantity)).Order());
    }

    [Fact]
    public async Task DeckSaveFailureRollsBackProfileAndReceiptAndRetrySucceeds()
    {
        var before = await Stored();
        failure.FailNext = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Teams().ChangeDeckAsync(session, Deck("retry")));
        var saved = await Stored();
        Assert.Equal(before.Progress.Single(x => x.Name == "accountInfo").ValueJson,
            saved.Progress.Single(x => x.Name == "accountInfo").ValueJson);
        Assert.DoesNotContain(saved.Progress, x => x.Name == "teamReceipts");
        Assert.NotNull(await Teams().ChangeDeckAsync(session, Deck("retry")));
        Assert.Equal(2, (int)JsonNode.Parse((await Stored()).Progress.Single(x => x.Name == "accountInfo").ValueJson)!["curDeckNo"]!);
    }

    [Fact]
    public async Task DeckSaveKeepsSessionAccountAndResetRemovesOnlyItsDeckAndReceipts()
    {
        var b = await accounts.CreateAsync("Deck B");
        await accounts.SelectAsync(b);
        var bSession = await accounts.OpenSelectedSessionAsync();
        await Teams().ChangeDeckAsync(session, Deck("a", 2));
        Assert.DoesNotContain((await Stored(bSession)).Progress, x => x.Name == "teamReceipts");
        await Teams().ChangeDeckAsync(bSession, Deck("b", 3));
        await accounts.ResetAsync(id);
        Assert.Null(await Teams().ChangeDeckAsync(session, Deck("stale")));
        Assert.Equal(3, (int)JsonNode.Parse((await Stored(bSession)).Progress.Single(x => x.Name == "accountInfo").ValueJson)!["curDeckNo"]!);
        await accounts.SelectAsync(id);
        var fresh = await accounts.OpenSelectedSessionAsync();
        var reset = await Stored(fresh);
        Assert.DoesNotContain(reset.Progress, x => x.Name == "teamReceipts");
        Assert.Equal(1, (int)JsonNode.Parse(reset.Progress.Single(x => x.Name == "accountInfo").ValueJson)!["curDeckNo"]!);
    }
    private static Dictionary<string, string> Finish(JsonObject started, bool cleared = true) => new()
    {
        ["stageID"] = "490101", ["gameKey"] = started["desc"]!["gameKey"]!.ToString(),
        ["finished"] = cleared ? "1" : "0", ["aliveCnt"] = "3"
    };
    private async Task<JsonObject> Call(string operation, Dictionary<string, string> parameters) =>
        Assert.IsType<JsonObject>(await stories.HandleAsync(session, operation, parameters));
    private async Task<Account> Stored(AccountSession? binding = null) =>
        Assert.IsType<Account>(await accounts.LoadGameAccountAsync(binding ?? session));
    private static long Balance(Account account, string resource) => account.Balances.Single(x => x.Resource == resource).Amount;

    [Fact]
    public async Task LegacyReceiptsRestoreMissingLoginClearProgressWithoutReplayingRewards()
    {
        var first = await Call("StartStory", Start("legacy-first"));
        await Call("FinishStory", Finish(first));
        var second = await Call("StartStory", Start("legacy-second"));
        await Call("FinishStory", Finish(second));
        var lost = await Call("StartStory", Start("legacy-lost"));
        await Call("FinishStory", Finish(lost, false));
        // Recreate the exact pre-fix database format while retaining receipts.
        await using (var db = contexts.CreateDbContext())
        {
            var progress = await db.Progress.SingleAsync(x => x.AccountId == id && x.Name == "stagePlayInfo");
            var info = JsonNode.Parse(progress.ValueJson)!;
            info["stageClearInfo"] = new JsonArray(new JsonObject
                { ["id"] = 777001, ["cc"] = 8, ["br"] = 2, ["extra"] = "preserve" });
            progress.ValueJson = info.ToJsonString();
            var story = await db.Progress.SingleAsync(x => x.AccountId == id && x.Name == "story");
            var state = JsonNode.Parse(story.ValueJson)!;
            var runs = new JsonObject();
            foreach (var storedRun in await db.StoryRuns.Where(x => x.AccountId == id).ToListAsync())
            {
                var run = JsonNode.Parse(storedRun.ValueJson)!.AsObject();
                run.Remove("cleared");
                run.Remove("clearRank");
                runs[storedRun.GameKey] = run;
            }
            state["runs"] = runs;
            var starts = new JsonObject();
            foreach (var receipt in await db.StoryStarts.Where(x => x.AccountId == id).ToListAsync())
                starts[receipt.RequestKey] = receipt.GameKey;
            state["starts"] = starts;
            await db.StoryRuns.Where(x => x.AccountId == id).ExecuteDeleteAsync();
            story.ValueJson = state.ToJsonString();
            await db.SaveChangesAsync();
        }
        var before = await Stored();
        await using (var db = contexts.CreateDbContext())
            await StoryRunMigration.MigrateLegacyAsync(db, Path.Combine(directory, "backups"));
        var login = new AccountResponses(new StartupResponses(ContentPath("startup-responses.json")))
            .Project("Login", await Stored(), 1);
        var restored = Assert.Single(login["desc"]!["stagePlayInfo"]!["stageClearInfo"]!.AsArray(),
            x => (int)x!["id"]! == 490101);
        Assert.Equal(490101, (int)restored!["id"]!);
        Assert.Equal(2, (int)restored["cc"]!);
        Assert.Equal(0, (int)restored["br"]!); // Old survivor rank was not recorded.
        await Call("GetStoryInfo", new());
        await Call("FinishStory", Finish(first));
        var after = await Stored();
        Assert.Equal(before.Balances.Select(x => (x.Resource, x.Amount)).Order(),
            after.Balances.Select(x => (x.Resource, x.Amount)).Order());
        Assert.Equal(before.Items.Select(x => (x.InstanceId, x.Quantity)).Order(),
            after.Items.Select(x => (x.InstanceId, x.Quantity)).Order());
        var allClears = JsonNode.Parse(after.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson)!["stageClearInfo"]!.AsArray();
        var clear = Assert.Single(allClears, x => (int)x!["id"]! == 490101);
        Assert.Equal(2, (int)clear!["cc"]!);
        var unrelated = Assert.Single(allClears, x => (int)x!["id"]! == 777001);
        Assert.Equal(8, (int)unrelated!["cc"]!);
        Assert.Equal("preserve", unrelated["extra"]!.GetValue<string>());
        var third = await Call("StartStory", Start("after-repair"));
        await Call("FinishStory", Finish(third));
        var stateAfter = JsonNode.Parse((await Stored()).Progress.Single(x => x.Name == "stagePlayInfo").ValueJson)!;
        var newClear = Assert.Single(stateAfter["stageClearInfo"]!.AsArray(), x => (int)x!["id"]! == 490101);
        Assert.Equal(3, (int)newClear!["cc"]!);
        Assert.Equal(3, (int)newClear["br"]!);
    }

    [Fact]
    public async Task ConcurrentRetriesAndRepeatClearGrantFirstRewardOnceAndSurviveReopen()
    {
        var before = await Stored();
        var starts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Call("StartStory", Start("first"))));
        Assert.All(starts, x => Assert.True(JsonNode.DeepEquals(starts[0], x)));
        Assert.Equal(Balance(before, "ge") - 4, Balance(await Stored(), "ge"));
        Assert.Equal(new[] { 1, 2, 3 }, starts[0]["desc"]!["expList"]!.AsArray().Select(x => (int)x!["slot"]!));
        var finishes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Call("FinishStory", Finish(starts[0]))));
        Assert.All(finishes, x => Assert.True(JsonNode.DeepEquals(finishes[0], x)));
        Assert.Equal(new long[] { 3, 1, 7 }, finishes[0]["desc"]!["Hero"]!.AsArray().Select(x => (long)x!["gid"]!));
        var saved = await Stored();
        Assert.Equal(Balance(before, "gcoin") + 25000, Balance(saved, "gcoin"));
        Assert.Equal(300, saved.Items.Single(x => x.ItemId == 10199001).Quantity);
        Assert.Equal(300, saved.Items.Single(x => x.ItemId == 10199002).Quantity);
        Assert.Equal(9, saved.Items.Single(x => x.ItemId == 1020001).Quantity);
        Assert.Equal(490102, (int)finishes[0]["desc"]!["themeInfo"]![0]!["normalInfo"]!["stageID"]!);
        Assert.Single(finishes[0]["desc"]!["themeInfo"]![0]!["normalInfo"]!["firstReward"]!.AsArray());
        // The captured starter consists of six level-60 heroes. Do not silently
        // apply an invented level/experience formula to that baseline.
        Assert.Equal(before.Characters.Select(x => (x.CharacterId, x.Level, x.Experience)).Order(),
            saved.Characters.Select(x => (x.CharacterId, x.Level, x.Experience)).Order());

        using var reopened = Administration();
        var replay = await Service(reopened).HandleAsync(session, "FinishStory", Finish(starts[0]));
        Assert.True(JsonNode.DeepEquals(finishes[0], replay));
        var again = await Call("StartStory", Start("second"));
        Assert.NotEqual(starts[0]["desc"]!["gameKey"]!.ToString(), again["desc"]!["gameKey"]!.ToString());
        var repeat = await Call("FinishStory", Finish(again));
        Assert.Equal(0, (int)repeat["desc"]!["isHeroExpFirst"]!);
        saved = await Stored();
        Assert.Equal(Balance(before, "ge") - 8, Balance(saved, "ge"));
        Assert.Equal(Balance(before, "gcoin") + 25000, Balance(saved, "gcoin"));
        Assert.Equal(300, saved.Items.Single(x => x.ItemId == 10199001).Quantity);
        Assert.Equal(18, saved.Items.Single(x => x.ItemId == 1020001).Quantity);
        var clear = Assert.Single(JsonNode.Parse(saved.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson)!["stageClearInfo"]!.AsArray());
        Assert.Equal(2, (int)clear!["cc"]!);
        Assert.Equal(3, (int)clear["br"]!);
        // maxis is inventory capacity (750), not an item instance watermark.
        Assert.Equal(before.Progress.Single(x => x.Name == "maxis").ValueJson,
            saved.Progress.Single(x => x.Name == "maxis").ValueJson);
    }

    [Fact]
    public async Task RewardsKeepUnlimitedStacksWithoutOverwritingExistingItemsAndIncludeLowProbabilityDrops()
    {
        await using (var db = contexts.CreateDbContext())
        {
            db.Items.Add(new AccountItem { AccountId = id, InstanceId = 500,
                ItemId = 10199001, ItemType = 101, Quantity = 998, DetailsJson = "{}" });
            await db.SaveChangesAsync();
        }
        // Low draw exercises each configured reward, including the 5% gear row.
        await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("MFF:DataDirectory", directory));
        stories = new StoryService(accounts, StoryContent.Load(ContentPath("story-content.json")), (min, _) => min,
            mailbox: app.Services.GetRequiredService<MailboxService>());
        var started = await Call("StartStory", Start("all-drops"));
        await Call("FinishStory", Finish(started));
        var saved = await Stored();
        var stacks = saved.Items.Where(x => x.ItemId == 10199001).OrderBy(x => x.InstanceId).ToArray();
        Assert.Single(stacks);
        Assert.Equal(1298, stacks[0].Quantity);
        Assert.Equal(500, stacks[0].InstanceId);
        Assert.Equal(1298, stacks.Sum(x => x.Quantity));
        Assert.DoesNotContain(saved.Items, x => x.ItemId == 13100);
        var mail = JsonNode.Parse(saved.Progress.Single(x => x.Name == "mailboxMessages").ValueJson)!.AsArray();
        Assert.Single(mail, row => (int?)row?["aID"] == 13100 && (int?)row?["aType"] == 300);
        Assert.Equal(6, saved.Items.Single(x => x.ItemId == 1020001).Quantity);
        Assert.Equal(200, saved.Items.Single(x => x.ItemId == 2001).Quantity);
        Assert.Equal(saved.Items.Count, saved.Items.Select(x => x.InstanceId).Distinct().Count());
    }

    [Fact]
    public async Task FailedStartAndFinishRollBackAllStateAndCanBeRetried()
    {
        var before = await Stored();
        failure.FailNext = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => stories.HandleAsync(session, "StartStory", Start("retry")));
        var failed = await Stored();
        Assert.Equal(Balance(before, "ge"), Balance(failed, "ge"));
        Assert.DoesNotContain(failed.Progress, x => x.Name == "story");
        await using (var db = contexts.CreateDbContext())
        {
            Assert.Empty(await db.StoryRuns.ToListAsync());
            Assert.Empty(await db.StoryStarts.ToListAsync());
        }
        var started = await Call("StartStory", Start("retry"));
        failure.FailNext = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => stories.HandleAsync(session, "FinishStory", Finish(started)));
        failed = await Stored();
        Assert.Equal(Balance(before, "gcoin"), Balance(failed, "gcoin"));
        Assert.Equal(before.Items.Count, failed.Items.Count);
        Assert.DoesNotContain("490102", failed.Progress.Single(x => x.Name == "story").ValueJson);
        Assert.Empty(JsonNode.Parse(failed.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson)!["stageClearInfo"]!.AsArray());
        await using (var db = contexts.CreateDbContext())
        {
            var run = Assert.Single(await db.StoryRuns.ToListAsync());
            Assert.Null(JsonNode.Parse(run.ValueJson)!["finish"]);
            Assert.Single(await db.StoryStarts.ToListAsync());
        }
        await Call("FinishStory", Finish(started));
        Assert.Equal(Balance(before, "gcoin") + 25000, Balance(await Stored(), "gcoin"));
    }

    [Fact]
    public async Task FailedBattleKeepsEnergyCostWithoutRewardsOrUnlockAndRetryDoesNotChangeOutcome()
    {
        var before = await Stored();
        var started = await Call("StartStory", Start("lost"));
        var finished = await Call("FinishStory", Finish(started, false));
        Assert.Empty(finished["desc"]!["attachedItemList"]!.AsArray());
        Assert.Empty(finished["desc"]!["Hero"]!.AsArray());
        Assert.Equal(490101, (int)finished["desc"]!["themeInfo"]![0]!["normalInfo"]!["stageID"]!);
        Assert.True(JsonNode.DeepEquals(finished, await Call("FinishStory", Finish(started))));
        var saved = await Stored();
        Assert.Equal(Balance(before, "ge") - 4, Balance(saved, "ge"));
        Assert.Equal(Balance(before, "gcoin"), Balance(saved, "gcoin"));
        Assert.Equal(before.Items.Count, saved.Items.Count);
        Assert.Empty(JsonNode.Parse(saved.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson)!["stageClearInfo"]!.AsArray());
    }

    [Fact]
    public async Task ResetWaitsForGameplayAndOldGenerationCannotWriteAfterReset()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var write = Task.Run(() => accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            account.Balances.Single(x => x.Resource == "ge").Amount = 123;
            return new JsonObject();
        }));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var reset = accounts.ResetAsync(id);
            Assert.False(reset.IsCompleted);
            release.Set();
            await write;
            Assert.True(File.Exists(await reset));
        }
        finally { release.Set(); }
        var invoked = false;
        Assert.Null(await accounts.ExecuteAsync<JsonObject>(session, (_, _) =>
        {
            invoked = true;
            return new JsonObject();
        }));
        Assert.False(invoked);
        session = await accounts.OpenSelectedSessionAsync();
        Assert.Equal(1, session.Generation);
        Assert.Equal(340, Balance(await Stored(), "ge"));
        Assert.DoesNotContain((await Stored()).Progress, x => x.Name == "story");
    }

    [Fact]
    public async Task SelectedAccountDoesNotStealAnotherSessionsStoryAndResetLeavesOtherAccountUntouched()
    {
        var b = await accounts.CreateAsync("Story B");
        await accounts.SelectAsync(b);
        var bSession = await accounts.OpenSelectedSessionAsync();
        var started = await Call("StartStory", Start("same-key"));
        await Call("FinishStory", Finish(started));
        Assert.Equal(340, Balance(await Stored(bSession), "ge"));
        Assert.DoesNotContain((await Stored(bSession)).Progress, x => x.Name == "story");
        var bStart = Assert.IsType<JsonObject>(await stories.HandleAsync(bSession, "StartStory", Start("same-key")));
        Assert.NotEqual(started["desc"]!["gameKey"]!.ToString(), bStart["desc"]!["gameKey"]!.ToString());
        await accounts.ResetAsync(id);
        Assert.Equal(336, Balance(await Stored(bSession), "ge"));
        Assert.NotNull(await stories.HandleAsync(bSession, "FinishStory", Finish(bStart)));
    }

    [Fact]
    public void GamePlaintextParameterParsingKeepsBase64PaddingAndPlus()
    {
        var parameters = new MffRequest("StartStory", "StartStory?heroes=MywxLDc%3D&cKey=a+b%2Bc==&data=x%26y").GetParameters();
        Assert.Equal("MywxLDc=", parameters["heroes"]);
        Assert.Equal("a+b+c==", parameters["cKey"]);
        Assert.Equal("x&y", parameters["data"]);
    }

    public Task DisposeAsync()
    {
        accounts.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(directory, true);
        return Task.CompletedTask;
    }

    private sealed class ContextFactory(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
    {
        public GameDbContext CreateDbContext() => new(options);
    }
    private sealed class FailureInterceptor : SaveChangesInterceptor
    {
        public bool FailNext { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("Injected gameplay persistence failure.");
            }
            return ValueTask.FromResult(result);
        }
    }
}
