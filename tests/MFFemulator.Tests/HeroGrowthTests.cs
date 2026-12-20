using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Game.Teams;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MFFemulator.Tests;

public sealed class HeroGrowthTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "mff-hero-growth", Guid.NewGuid().ToString("N"));
    private readonly FailureInterceptor failure = new();
    private ContextFactory contexts = null!;
    private AccountAdministration accounts = null!;
    private AccountSession session = null!;
    private HeroGrowthService growth = null!;
    private HeroGrowthContent content = null!;
    private long id;
    private static string PathFor(string name) => Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", name);
    private static string B64(string text) => Convert.ToBase64String(Encoding.ASCII.GetBytes(text));
    private AccountAdministration Administration(ContextFactory? factory = null) => new(factory ?? contexts,
        StarterTemplateLoader.Load(PathFor("starter-template.json")), TimeProvider.System, Path.Combine(directory, "backups"));
    private static Dictionary<string, string> P(params (string Key, string Value)[] values) => values.ToDictionary(x => x.Key, x => x.Value);
    private static Dictionary<string, string> Summon(long isn = 80) => P(("heroGroupID", "13"), ("itemType", "100"), ("isn", isn.ToString()), ("cKey", "summon"));
    private static Dictionary<string, string> Rank(int target = 2, string serials = "80", long hero = 1001301) =>
        P(("heroGroupID", "13"), ("heroID", hero.ToString()), ("targetGrade", target.ToString()), ("materialISNList", B64(serials)), ("cKey", "rank"));
    private static Dictionary<string, string> Mastery(int target = 1) => P(("heroGroupID", "13"), ("targetAwakeLv", target.ToString()),
        ("heroMapISN", "0"), ("artefactISN", "81"), ("cKey", "mastery"));
    private static Dictionary<string, string> Chip(string selection = "13-82-1", string key = "chip") =>
        P(("itemType", "302"), ("type", "1"), ("cnt", selection.Split(',').Sum(x => int.Parse(x.Split('-')[2])).ToString()),
            ("data", B64(selection)), ("cKey", key));
    private static AccountCharacter Hero(Account account) => account.Characters.Single(x => (int)JsonNode.Parse(x.DetailsJson)!["gid"]! == 13);
    private static long Gold(Account account) => account.Balances.Single(x => x.Resource == "gcoin").Amount;
    private Task<Account?> Stored(AccountSession? target = null) => accounts.LoadGameAccountAsync(target ?? session);
    private static string Json(object? value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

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
        id = await accounts.CreateAsync("Growth A");
        session = await accounts.OpenSelectedSessionAsync();
        content = HeroGrowthContent.Load(PathFor("hero-growth-content.json"));
        growth = new HeroGrowthService(accounts, content);
    }

    private Task<JsonObject?> Seed(AccountSession? target = null) => accounts.ExecuteAsync<JsonObject>(target ?? session, (account, _) =>
    {
        account.Balances.Single(x => x.Resource == "gcoin").Amount = 2000000;
        foreach (var row in new[] { (80L, 1000013, 100, 100L), (81L, 1020004, content.Masteries["13:1"].MaterialType, 100L),
                     (82L, 3001, 302, 1L), (83L, 3005, 302, 100L) })
            account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = row.Item1,
                ItemId = row.Item2, ItemType = row.Item3, Quantity = row.Item4,
                DetailsJson = "{\"lockYN\":0,\"unknown\":{\"kept\":null}}" });
        return new JsonObject();
    });

    [Fact]
    public async Task ChapterRewardsFundTheWholeGrowthModuleAndSurviveReopening()
    {
        await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("MFF:DataDirectory", Path.Combine(directory, "mail-rules")));
        var stories = new StoryService(accounts, StoryContent.Load(PathFor("story-content.json")), (min, _) => min,
            content, app.Services.GetRequiredService<MailboxService>());
        foreach (var stage in new[] { 490101, 490102, 490103, 490201 }) await Fight(stage, "MywxLDc=");
        var before = Assert.IsType<Account>(await Stored());
        var bio = before.Items.Single(x => x.ItemId == 1000013);
        var summon = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "UseItem", Summon(bio.InstanceId)));
        Assert.Equal(1, summon.Items[0].Quantity);
        var teams = new TeamService(accounts, TeamContent.Load(PathFor("team-response.json")));
        await teams.ChangeDeckAsync(session, P(("heroID", "1091000326,1001301,1041000726,0,0,0,0,0,0,0,0,0,0,0,0"),
            ("curDeck", "1"), ("startIdx", "0,0,0,0,0"), ("cKey", "growth-team")));
        await Fight(490202, B64("3,13,7"));
        var leveled = Hero(Assert.IsType<Account>(await Stored()));
        Assert.True(leveled.Level >= 10);
        Assert.Equal(98076, Enumerable.Range(1, leveled.Level - 1).Sum(x => content.Thresholds[x]) + leveled.Experience);
        var skillRequest = P(("heroID", "1001301"), ("heroGroupID", "13"),
            ("skillIDs", B64("100130101-100130102")), ("cKey", "ordinary"));
        var skills = new SkillService(accounts, SkillContent.Load(PathFor("skill-content.json")));
        var upgraded = Assert.IsType<JsonObject>(await skills.EnhanceAsync(session, skillRequest));
        await Fight(490201, B64("3,13,7"));
        await Fight(490201, B64("3,13,7"));
        var rankRequest = Rank(serials: bio.InstanceId.ToString());
        var ranked = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "EvolveHeroMulti", rankRequest));
        var saved = Assert.IsType<Account>(await Stored());
        var stone = saved.Items.Single(x => x.ItemId == 1020004);
        var masteryRequest = Mastery(); masteryRequest["artefactISN"] = stone.InstanceId.ToString();
        var mastered = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "AwakenHeroMulti", masteryRequest));
        Assert.Equal(3, mastered.MaterialQuantity);
        await Fight(490203, B64("3,13,7"));
        using var reopened = Administration();
        var final = Assert.IsType<Account>(await reopened.LoadGameAccountAsync(session));
        Assert.Equal(1001302, Hero(final).CharacterId);
        Assert.Equal(1, (int)JsonNode.Parse(Hero(final).DetailsJson)!["aLv"]!);
        Assert.Contains(JsonNode.Parse(Hero(final).DetailsJson)!["skill"]!.AsArray(), x => (int)x! == 100130102);
        Assert.Equal(623000, Gold(final));
        Assert.Equal(308, final.Balances.Single(x => x.Resource == "ge").Amount);
        Assert.Contains(JsonNode.Parse(final.Progress.Single(x => x.Name == "accountInfo").ValueJson)!["heroID"]!.AsArray(), x => (long)x! == 1001302);
        Assert.Equal(6, JsonNode.Parse(final.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson)!["stageClearInfo"]!.AsArray().Count);
        var reopenedGrowth = new HeroGrowthService(reopened, content);
        Assert.Equal(Json(ranked), Json(await reopenedGrowth.HandleAsync(session, "EvolveHeroMulti", rankRequest)));
        Assert.True(JsonNode.DeepEquals(upgraded, await new SkillService(reopened, SkillContent.Load(PathFor("skill-content.json")))
            .EnhanceAsync(session, skillRequest)));
        Assert.Equal(623000, Gold(Assert.IsType<Account>(await reopened.LoadGameAccountAsync(session))));

        async Task Fight(int stage, string heroes)
        {
            var began = Assert.IsType<JsonObject>(await stories.HandleAsync(session, "StartStory", P(("stageID", stage.ToString()),
                ("heroes", heroes), ("cKey", Guid.NewGuid().ToString("N")))));
            var finish = P(("stageID", stage.ToString()), ("gameKey", began["desc"]!["gameKey"]!.ToString()), ("finished", "1"), ("aliveCnt", "3"));
            var response = await stories.HandleAsync(session, "FinishStory", finish);
            Assert.True(JsonNode.DeepEquals(response, await stories.HandleAsync(session, "FinishStory", finish)));
        }
    }

    [Fact]
    public async Task OneEnhanceSkillRequestCanAdvanceOneSkillAcrossAdjacentLevels()
    {
        await Seed();
        await growth.HandleAsync(session, "UseItem", Summon());
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            Hero(account).Level = 40;
            return new JsonObject();
        });
        var skills = new SkillService(accounts, SkillContent.Load(PathFor("skill-content.json")));
        var request = P(("heroID", "1001301"), ("heroGroupID", "13"),
            ("skillIDs", B64("100130101-100130104")), ("cKey", "one-press-four-levels"));

        failure.FailNext = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => skills.EnhanceAsync(session, request));
        var unchanged = Assert.IsType<Account>(await Stored());
        Assert.Equal(2000000, Gold(unchanged));
        Assert.Equal(100130101, (int)JsonNode.Parse(Hero(unchanged).DetailsJson)!["skill"]![0]!);
        Assert.DoesNotContain(unchanged.Progress, x => x.Name == "skillReceipts");
        var response = Assert.IsType<JsonObject>(await skills.EnhanceAsync(session, request));
        Assert.Equal(100130104, (int)response["desc"]!["skill"]![0]!);
        Assert.Equal(1611000, (long)response["desc"]!["coin"]!);
        var replay = new Dictionary<string, string>(request) { ["cKey"] = "new-transport-key" };
        Assert.True(JsonNode.DeepEquals(response, await skills.EnhanceAsync(session, replay)));
        var saved = Assert.IsType<Account>(await Stored());
        Assert.Equal(1611000, Gold(saved));
        Assert.Equal(100130104, (int)JsonNode.Parse(Hero(saved).DetailsJson)!["skill"]![0]!);
    }

    [Fact]
    public async Task ChipsApplyKnownThresholdsAutomaticEquipmentAndTheStarCap()
    {
        await Seed();
        await growth.HandleAsync(session, "UseItem", Summon());
        var first = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "UseItem", Chip()));
        Assert.Equal(2, (int)first.Hero["lv"]!);
        Assert.Equal(236, (long)first.Hero["exp"]!);
        Assert.Equal(0, first.Items[0].Quantity);
        var body = first.Hero["equipments"]!.AsArray();
        Assert.Equal(new[] { 100130101, 100130201, 100130301, 100130401 }, body.Select(x => (int)x!["id"]!));
        Assert.All(body, x => Assert.NotEmpty((string)x!["opt"]!));
        var capped = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "UseItem", Chip("13-83-100", "cap")));
        Assert.Equal(40, (int)capped.Hero["lv"]!);
        Assert.Equal(0, (long)capped.Hero["exp"]!);
        Assert.Equal(new[] { 100130105, 100130205, 100130305, 100130405 },
            capped.Hero["equipments"]!.AsArray().Select(x => (int)x!["id"]!));
        var late = await growth.HandleAsync(session, "UseItem", Chip());
        Assert.Equal(Json(first), Json(late));
        var saved = Assert.IsType<Account>(await Stored());
        Assert.Equal(40, Hero(saved).Level);
        Assert.DoesNotContain(saved.Items, x => x.InstanceId is 82 or 83);
        Assert.Equal(2000000, Gold(saved));
    }

    [Fact]
    public async Task BulkRankPreservesLearnedSkillsUnknownFieldsAndSelectedStackIdentity()
    {
        await Seed();
        await growth.HandleAsync(session, "UseItem", Summon());
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            var hero = Hero(account); var value = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            value["skill"]![0] = 100130103; value["extension"] = new JsonObject { ["unknown"] = null };
            hero.DetailsJson = value.ToJsonString();
            account.Items.Single(x => x.InstanceId == 80).Quantity = 8;
            account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 84, ItemId = 1000013,
                ItemType = 100, Quantity = 22, DetailsJson = "{\"lockYN\":1}" });
            return new JsonObject();
        });
        var request = Rank(3, "80,84");
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => growth.HandleAsync(session, "EvolveHeroMulti", request)));
        var ranked = Assert.IsType<HeroGrowthResult>(results[0]);
        Assert.All(results, x => Assert.Equal(Json(ranked), Json(x!)));
        Assert.Equal(new[] { 100130103, 100130201, 100130301 }, ranked.Hero["skill"]!.AsArray().Select(x => (int)x!));
        Assert.True(ranked.Hero["extension"]!.AsObject().ContainsKey("unknown"));
        Assert.Equal(45, (int)ranked.Hero["mLv"]!);
        Assert.Equal(new long[] { 80, 84 }, ranked.Items.Select(x => x.InstanceId));
        Assert.All(ranked.Items, x => Assert.Equal(0, x.Quantity));
        Assert.Equal(1, ranked.Items[1].LockYN);
        Assert.Equal(1938000, Gold(Assert.IsType<Account>(await Stored())));
        Assert.Equal(7875, (long)ranked.Aro["agge"]!);
        Assert.Equal(4, (int)ranked.Aro["aggl"]!);
        Assert.DoesNotContain(Assert.IsType<Account>(await Stored()).Characters, x => x.CharacterId == 1001301);
    }

    [Fact]
    public async Task MasteryBulkCostAndLateReceiptDoNotRestoreAnEarlierLevel()
    {
        await Seed(); await growth.HandleAsync(session, "UseItem", Summon());
        await growth.HandleAsync(session, "EvolveHeroMulti", Rank(3));
        var first = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "AwakenHeroMulti", Mastery()));
        var second = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "AwakenHeroMulti", Mastery(3)));
        Assert.Equal(10, second.MaterialQuantity);
        Assert.Equal(62_000, (long)first.Ugi["gcoin"]! - (long)second.Ugi["gcoin"]!);
        Assert.Equal(Json(first), Json(await growth.HandleAsync(session, "AwakenHeroMulti", Mastery())));
        Assert.Equal(3, (int)JsonNode.Parse(Hero(Assert.IsType<Account>(await Stored())).DetailsJson)!["aLv"]!);
    }

    [Theory]
    [InlineData("summon")]
    [InlineData("chip")]
    [InlineData("rank")]
    [InlineData("mastery")]
    public async Task EveryGrowthWriteRollsBackResourcesHeroSerialsAgentAndReceiptOnSaveFailure(string action)
    {
        await Seed();
        if (action != "summon") await growth.HandleAsync(session, "UseItem", Summon());
        var before = Json(Assert.IsType<Account>(await Stored()));
        await using var db = contexts.CreateDbContext();
        var receiptCount = await db.HeroGrowthReceipts.CountAsync();
        var operation = action switch { "rank" => "EvolveHeroMulti", "mastery" => "AwakenHeroMulti", _ => "UseItem" };
        var request = action switch { "chip" => Chip(), "rank" => Rank(), "mastery" => Mastery(), _ => Summon() };
        failure.FailNext = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => growth.HandleAsync(session, operation, request));
        Assert.Equal(before, Json(Assert.IsType<Account>(await Stored())));
        Assert.Equal(receiptCount, await db.HeroGrowthReceipts.CountAsync());
        Assert.NotNull(await growth.HandleAsync(session, operation, request));
        Assert.Equal(receiptCount + 1, await db.HeroGrowthReceipts.CountAsync());
    }

    [Fact]
    public async Task GrowthIsIsolatedByAccountAndResetBackupRecoversItsReceipts()
    {
        await Seed();
        var b = await accounts.CreateAsync("Growth B"); await accounts.SelectAsync(b);
        var sessionB = await accounts.OpenSelectedSessionAsync(); await Seed(sessionB);
        var beforeB = Json(Assert.IsType<Account>(await Stored(sessionB)));
        await growth.HandleAsync(session, "UseItem", Summon());
        var receipt = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "EvolveHeroMulti", Rank()));
        Assert.Equal(beforeB, Json(Assert.IsType<Account>(await Stored(sessionB))));
        var backup = await accounts.ResetAsync(id);
        await using (var db = contexts.CreateDbContext())
            Assert.False(await db.HeroGrowthReceipts.AnyAsync(x => x.AccountId == id));
        Assert.Null(await growth.HandleAsync(session, "EvolveHeroMulti", Rank()));
        Assert.Equal(beforeB, Json(Assert.IsType<Account>(await Stored(sessionB))));
        var restore = Path.Combine(directory, "restored.db"); File.Copy(backup, restore);
        var restoredFactory = new ContextFactory(new DbContextOptionsBuilder<GameDbContext>().UseSqlite($"Data Source={restore};Pooling=False").Options);
        using var restored = Administration(restoredFactory);
        Assert.Equal(Json(receipt), Json(await new HeroGrowthService(restored, content).HandleAsync(session, "EvolveHeroMulti", Rank())));
        Assert.Equal(1001302, Hero(Assert.IsType<Account>(await restored.LoadGameAccountAsync(session))).CharacterId);
    }

    [Fact]
    public async Task FailedStoryGivesNoExperienceAndLateFinishDoesNotRollbackChipGrowth()
    {
        await Seed(); await growth.HandleAsync(session, "UseItem", Summon());
        await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("MFF:DataDirectory", Path.Combine(directory, "mail-rules")));
        var stories = new StoryService(accounts, StoryContent.Load(PathFor("story-content.json")), (min, _) => min,
            content, app.Services.GetRequiredService<MailboxService>());
        var started = Assert.IsType<JsonObject>(await stories.HandleAsync(session, "StartStory", P(("stageID", "490101"),
            ("heroes", B64("3,13,7")), ("cKey", "fail"))));
        var finish = P(("stageID", "490101"), ("gameKey", started["desc"]!["gameKey"]!.ToString()), ("finished", "0"));
        await stories.HandleAsync(session, "FinishStory", finish);
        Assert.Equal(1, Hero(Assert.IsType<Account>(await Stored())).Level);
        started = Assert.IsType<JsonObject>(await stories.HandleAsync(session, "StartStory", P(("stageID", "490101"),
            ("heroes", B64("3,13,7")), ("cKey", "clear"))));
        finish["gameKey"] = started["desc"]!["gameKey"]!.ToString(); finish["finished"] = "1";
        var original = await stories.HandleAsync(session, "FinishStory", finish);
        await growth.HandleAsync(session, "UseItem", Chip());
        var advanced = HeroGrowthService.Snapshot(Hero(Assert.IsType<Account>(await Stored())));
        Assert.True(JsonNode.DeepEquals(original, await stories.HandleAsync(session, "FinishStory", finish)));
        Assert.True(JsonNode.DeepEquals(advanced, HeroGrowthService.Snapshot(Hero(Assert.IsType<Account>(await Stored())))));
    }

    [Fact]
    public void InventorySerialsRemainMonotonicAfterTheHighestStackIsExhausted()
    {
        var account = new Account { Id = 9, Label = "serial", TemplateId = "test", Items = [new AccountItem
        { AccountId = 9, InstanceId = 88, ItemId = 1000013, ItemType = 100, Quantity = 5, DetailsJson = "{\"lockYN\":1,\"extra\":null}" }] };
        var consumed = InventoryChanges.Consume(account, account.Items[0], 5);
        Assert.Empty(account.Items);
        Assert.Equal(1, consumed.LockYN);
        var added = Assert.Single(InventoryChanges.Add(account, 3001, 302, 999, 1));
        Assert.Equal(89, added.InstanceId);
        Assert.Equal(88, consumed.InstanceId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ResetFailureKeepsGrowthReceiptsAndResourcesAtBothSavePoints(int savePoint)
    {
        await Seed();
        var receipt = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "UseItem", Summon()));
        var before = Json(Assert.IsType<Account>(await Stored()));
        failure.SavesBeforeFailure = savePoint;
        await Assert.ThrowsAsync<InvalidOperationException>(() => accounts.ResetAsync(id));
        Assert.Equal(before, Json(Assert.IsType<Account>(await Stored())));
        Assert.Equal(Json(receipt), Json(await growth.HandleAsync(session, "UseItem", Summon())));
        await using var db = contexts.CreateDbContext();
        Assert.Equal(1, await db.HeroGrowthReceipts.CountAsync());
    }

    [Fact]
    public async Task ReceiptSchemaRoundTripKeepsUnknownNullAndRestoresReplayWithoutHotHistory()
    {
        await Seed(); await growth.HandleAsync(session, "UseItem", Summon());
        var ranked = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "EvolveHeroMulti", Rank()));
        string original;
        await using (var db = contexts.CreateDbContext())
        {
            var row = await db.HeroGrowthReceipts.SingleAsync(x => x.RequestKey == "rank:13:2");
            var value = JsonNode.Parse(row.ValueJson)!.AsObject();
            value["unknown"] = new JsonObject { ["nested"] = null };
            original = row.ValueJson = value.ToJsonString();
            db.Progress.Add(new AccountProgress { AccountId = id, Name = "heroGrowthReceipts",
                ValueJson = "{\"opaque\":{\"kept\":null},\"text\":\"preserve\",\"flag\":false}" });
            await db.SaveChangesAsync();
            await db.GetService<IMigrator>().MigrateAsync("20261216052603_StoryRunReceipts");
        }
        await using (var db = contexts.CreateDbContext())
        {
            var old = JsonNode.Parse((await db.Progress.SingleAsync(x => x.AccountId == id && x.Name == "heroGrowthReceipts")).ValueJson)!;
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(original), old["rank:13:2"]));
            Assert.Null(old["opaque"]!["kept"]);
            Assert.Equal("preserve", (string)old["text"]!);
            Assert.False((bool)old["flag"]!);
            await db.GetService<IMigrator>().MigrateAsync();
        }
        await using (var db = contexts.CreateDbContext())
        {
            Assert.Equal(2, await db.HeroGrowthReceipts.CountAsync());
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(original), JsonNode.Parse(
                (await db.HeroGrowthReceipts.SingleAsync(x => x.RequestKey == "rank:13:2")).ValueJson)));
            var extras = JsonNode.Parse((await db.Progress.SingleAsync(x => x.AccountId == id && x.Name == "heroGrowthReceipts")).ValueJson)!;
            Assert.Equal(new[] { "flag", "opaque", "text" }, extras.AsObject().Select(x => x.Key).Order());
        }
        Assert.Equal(Json(ranked), Json(await growth.HandleAsync(session, "EvolveHeroMulti", Rank())));
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RankUpdatesRepresentativeOnlyWhenItReferencesTheReplacedHero(bool representative)
    {
        await Seed(); await growth.HandleAsync(session, "UseItem", Summon());
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            var fragment = account.Progress.Single(x => x.Name == "accountInfo");
            var profile = JsonNode.Parse(fragment.ValueJson)!.AsObject();
            profile["repHeroId"] = representative ? 1001301L : 1091000326L;
            profile["heroID"] = new JsonArray(1001301L, 1001301L, 0L);
            fragment.ValueJson = profile.ToJsonString(); return new JsonObject();
        });
        var result = Assert.IsType<HeroGrowthResult>(await growth.HandleAsync(session, "EvolveHeroMulti", Rank()));
        Assert.Equal(representative ? 1001302L : (long?)null, result.RepresentativeHero);
        var projected = new MFFemulator.Server.Protocol.HeroGrowthResponses(PathFor("hero-growth-shapes.json")).Project(result);
        Assert.Equal(representative ? 1001302L : (long?)null, (long?)projected["desc"]!["repHeroId"]);
        using var reopened = Administration();
        var state = (await reopened.LoadGameAccountAsync(session))!;
        var info = JsonNode.Parse(state.Progress.Single(x => x.Name == "accountInfo").ValueJson)!;
        Assert.Equal(representative ? 1001302L : 1091000326L, (long)info["repHeroId"]!);
        Assert.Equal(new long[] { 1001302, 1001302, 0 }, info["heroID"]!.AsArray().Select(x => (long)x!));
    }

    [Theory]
    [InlineData(100020107, 40, 448000)]
    [InlineData(100020110, 250, 2272000)]
    public async Task CurrentHulkMaterialSkillConsumesMultipleStacksAndReplaysAfterReopening(int target, long material, long cost)
    {
        var catalog = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
            "content", "12.4.1", "skill-content.json"))).RootElement;
        var transition = catalog.GetProperty("transitions").EnumerateObject().Single(x =>
            x.Value.GetProperty("before").GetInt32() == 100020106 && x.Value.GetProperty("after").GetInt32() == 100020107);
        Assert.Equal(448000, transition.Value.GetProperty("coinCost").GetInt64());
        Assert.Equal(40, transition.Value.GetProperty("materials").GetProperty("1330001").GetInt32());
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            var original = account.Characters.First();
            var details = JsonNode.Parse(original.DetailsJson)!.AsObject();
            details["gid"] = 2;
            details["skill"] = new JsonArray(100020106, 100020206, 100020306);
            account.Characters.Remove(original);
            account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = 1000201,
                Level = 80, DetailsJson = details.ToJsonString() });
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 3_000_000;
            account.Items.AddRange(new[] { (90L, 20L), (91L, material - 20) }.Select(x => new AccountItem
            { AccountId = account.Id, InstanceId = x.Item1, ItemId = 1330001, ItemType = 133,
                Quantity = x.Item2, DetailsJson = "{\"lockYN\":0}" }));
            return new JsonObject();
        });
        var before = Convert.ToBase64String(Encoding.ASCII.GetBytes($"100020106-{target}"));
        var request = P(("heroID", "1000201"), ("heroGroupID", "2"), ("skillIDs", before), ("cKey", "hulk-6-7"));
        var service = new SkillService(accounts, SkillContent.Load(PathFor("skill-content.json")));
        failure.FailNext = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnhanceAsync(session, request));
        var rolledBack = Assert.IsType<Account>(await Stored());
        Assert.Equal(3_000_000, Gold(rolledBack));
        Assert.Equal(new long[] { 20, material - 20 }, rolledBack.Items.Where(x => x.ItemId == 1330001).OrderBy(x => x.InstanceId).Select(x => x.Quantity));
        var response = Assert.IsType<JsonObject>(await service.EnhanceAsync(session, request));
        Assert.Equal(3_000_000 - cost, (long)response["desc"]!["coin"]!);
        Assert.Equal(new long[] { 0, 0 }, (response["desc"]!["item"]!.AsArray().Select(x => (long)x!["qty"]!)));
        using var reopened = Administration();
        var replay = await new SkillService(reopened, SkillContent.Load(PathFor("skill-content.json"))).EnhanceAsync(session,
            P(("heroID", "1000201"), ("heroGroupID", "2"), ("skillIDs", before), ("cKey", "new-key")));
        Assert.True(JsonNode.DeepEquals(response, replay));
        var persisted = Assert.IsType<Account>(await reopened.LoadGameAccountAsync(session));
        Assert.Equal(target, (int)JsonNode.Parse(persisted.Characters.Single(x => x.CharacterId == 1000201).DetailsJson)!["skill"]![0]!);
        Assert.Equal(3_000_000 - cost, Gold(persisted));
    }

    public Task DisposeAsync()
    {
        accounts.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(directory, true);
        return Task.CompletedTask;
    }
    private sealed class ContextFactory(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
    { public GameDbContext CreateDbContext() => new(options); }
    private sealed class FailureInterceptor : SaveChangesInterceptor
    {
        public bool FailNext { get; set; }
        public int SavesBeforeFailure { get; set; } = -1;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (FailNext || SavesBeforeFailure == 0)
            {
                FailNext = false; SavesBeforeFailure = -1;
                throw new InvalidOperationException("Injected hero growth save failure.");
            }
            if (SavesBeforeFailure > 0) SavesBeforeFailure--;
            return ValueTask.FromResult(result);
        }
    }
}
