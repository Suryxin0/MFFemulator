using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MFFemulator.Tests;

public sealed class HigherGrowthTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "mff-higher-growth", Guid.NewGuid().ToString("N"));
    private Factory factory = null!;
    private AccountAdministration accounts = null!;
    private AccountSession session = null!;
    private HigherGrowthContent content = null!;
    private EquipmentContent equipment = null!;
    private HeroGrowthContent basic = null!;
    private HigherGrowthService service = null!;
    private static string PathFor(string name) => Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", name);
    private static string Json(object? value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
    private static string B64(string text) => Convert.ToBase64String(Encoding.ASCII.GetBytes(text));
    private static AccountCharacter Hero(Account a) => a.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 2);
    private Task<Account?> Stored() => accounts.LoadGameAccountAsync(session);
    private AccountAdministration Administration() => new(factory, StarterTemplateLoader.Load(PathFor("starter-template.json")),
        new FixedTime(), Path.Combine(directory, "backups"));
    private static Dictionary<string, string> P(string key) => new() { ["heroGroupID"] = "2", ["cKey"] = key };

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        factory = new Factory(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={Path.Combine(directory, "mff.db")};Pooling=False;Foreign Keys=True").Options);
        await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        db.ServerStates.Add(new ServerState()); await db.SaveChangesAsync();
        accounts = Administration(); await accounts.CreateAsync("Higher A"); session = await accounts.OpenSelectedSessionAsync();
        content = HigherGrowthContent.Load(PathFor("higher-growth-content.json"));
        equipment = EquipmentContent.Load(PathFor("equipment-content.json"));
        basic = HeroGrowthContent.Load(PathFor("hero-growth-content.json"));
        service = new HigherGrowthService(accounts, content, equipment, basic, (min, _) => min);
        await Seed();
    }

    private Task<JsonObject?> Seed(int tier = 2, int pg = 0, int level = 60, int rank = 20, int search = 100000) =>
        accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            var form = content.Heroes.Values.Single(x => x.Group == 2 && x.Tier == tier && x.Grade == 6 && x.Uniform == 0);
            account.Characters.RemoveAll(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 2);
            var details = basic.Summons[2].Hero.DeepClone().AsObject();
            foreach (var name in new[] { "id", "lv", "exp" }) details.Remove(name);
            details["grade"] = 6; details["aLv"] = 6; details["pg"] = pg; details["mLv"] = level;
            details["psp"] = search; details["rpup"] = 0;
            details["preserved"] = new JsonObject { ["nested"] = null };
            details["cosID"] = 987654; // Preserve serialized costume identity, do not replace with uniform group.
            details["skill"] = new JsonArray(form.Skills.Take(6).Select((x, i) => (JsonNode)JsonValue.Create(x + (i == 3 ? 0 : 3))!).ToArray());
            foreach (var entry in details["equipments"]!.AsArray())
            {
                var gear = equipment.Equipment.Values.Single(x => x.Group == 2 && x.Slot == (int)entry!["type"]! && x.Rank == rank);
                entry!["id"] = gear.Id; entry["opt"] = "source-options";
            }
            account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id,
                Level = level, Experience = 0, DetailsJson = details.ToJsonString() });
            var profile = account.Progress.Single(x => x.Name == "accountInfo");
            var value = JsonNode.Parse(profile.ValueJson)!.AsObject();
            value["heroID"] = new JsonArray(form.Id, 0, 0); value["repHeroId"] = form.Id;
            profile.ValueJson = value.ToJsonString();
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 100000000;
            account.Items.Clear();
            var materials = content.Potentials.Values.SelectMany(x => x.Materials.Select(m => (m.Id, m.Type)))
                .Concat(content.Tiers.Values.SelectMany(x => x.Materials.Select(m => (m.Id, m.Type))))
                .Concat(new[] { (9982, 0), (1000002, 100), (1000001, 100) }).DistinctBy(x => x.Item1);
            foreach (var (id, type) in materials)
                account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = id, ItemId = id,
                    ItemType = type, Quantity = 100000, DetailsJson = "{\"lockYN\":1,\"unknown\":null}" });
            return new JsonObject();
        });

    [Theory]
    [InlineData(325, 3951, 2, 0, 60, 20, 1, 60)]
    [InlineData(326, 3961, 2, 0, 60, 20, 1, 60)]
    [InlineData(329, 3931, 3, 6, 70, 25, 7, 70)]
    [InlineData(331, 3941, 3, 6, 70, 25, 7, 70)]
    [InlineData(360, 9941, 4, 12, 80, 30, 13, 80)]
    [InlineData(361, 9951, 4, 12, 80, 30, 13, 80)]
    [InlineData(322, 3801, 2, 1, 60, 20, 2, 62)]
    [InlineData(323, 3901, 2, 1, 60, 20, 3, 64)]
    [InlineData(332, 3811, 3, 7, 70, 25, 8, 72)]
    [InlineData(333, 3911, 3, 7, 70, 25, 9, 74)]
    [InlineData(362, 9961, 4, 13, 80, 30, 14, 82)]
    [InlineData(363, 9971, 4, 13, 80, 30, 15, 84)]
    public async Task PotentialTicketsUseCurrentItemTargetsWithoutSpendingGold(int type, int id,
        int tier, int pg, int level, int rank, int target, int targetLevel)
    {
        await Seed(tier, pg, level, rank, search: 321);
        await AddPotentialTicket(type, id);
        var tickets = PotentialTickets();
        var result = Assert.IsType<PotentialTicketResult>(await tickets.UseAsync(session, type, 97801, 2, "same-ticket"));
        Assert.Equal(target, (int)result.Hero["pg"]!);
        Assert.Equal(targetLevel, (int)result.Hero["lv"]!);
        Assert.Equal(targetLevel, (int)result.Hero["mLv"]!);
        Assert.Equal(targetLevel == level ? 0 : 321, (int)result.Hero["psp"]!);
        Assert.Equal(987654, (int)result.Hero["cosID"]!);
        Assert.NotNull(result.Hero["preserved"]);
        Assert.Equal(1, result.Ticket.Quantity);
        using var restarted = Administration();
        var retry = Assert.IsType<PotentialTicketResult>(await new PotentialTicketService(restarted, content,
            ItemIndexContent.Load(PathFor("item-index.json.gz"))).UseAsync(session, type, 97801, 2, "same-ticket"));
        Assert.True(JsonNode.DeepEquals(result.Hero, retry.Hero));
        Assert.Equal(result.Ticket, retry.Ticket);
        var account = (await Stored())!;
        Assert.Equal(1, account.Items.Single(x => x.InstanceId == 97801).Quantity);
        Assert.Equal(100000000, account.Balances.Single(x => x.Resource == "gcoin").Amount);
        Assert.Equal(targetLevel, Hero(account).Level);
        Assert.Equal(target, (int)JsonNode.Parse(Hero(account).DetailsJson)!["pg"]!);
    }

    [Fact]
    public async Task PotentialTicketRollbackAndAccountOwnershipAreAtomic()
    {
        await Seed(search: 12);
        await AddPotentialTicket(325, 3951);
        var tickets = PotentialTickets();
        var otherId = await accounts.CreateAsync("Ticket B");
        await accounts.SelectAsync(otherId);
        var other = await accounts.OpenSelectedSessionAsync();
        Assert.Null(await tickets.UseAsync(other, 325, 97801, 2, "other"));
        Assert.Null(await tickets.UseAsync(session, 326, 97801, 2, "wrong type"));
        Assert.Null(await tickets.UseAsync(session, 325, 97801, 999999, "unknown group"));
        await using var db = factory.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailPotentialTicket BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'potential ticket fault'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => tickets.UseAsync(session, 325, 97801, 2, "rollback"));
        var account = (await Stored())!;
        Assert.Equal(2, account.Items.Single(x => x.InstanceId == 97801).Quantity);
        Assert.Equal(0, (int)JsonNode.Parse(Hero(account).DetailsJson)!["pg"]!);
        Assert.Empty(await db.HeroGrowthReceipts.ToListAsync());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailPotentialTicket;");
        Assert.NotNull(await tickets.UseAsync(session, 325, 97801, 2, "rollback"));
    }

    private PotentialTicketService PotentialTickets() => new(accounts, content, ItemIndexContent.Load(PathFor("item-index.json.gz")));

    private Task<JsonObject?> AddPotentialTicket(int type, int id) => accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
    {
        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 97801, ItemId = id,
            ItemType = type, Quantity = 2, DetailsJson = "{\"lockYN\":0}" });
        return new JsonObject();
    });

    [Theory]
    [InlineData(314, 2901, 1, 0, 60, 20, 0, 60)]
    [InlineData(315, 2951, 1, 0, 50, 5, 0, 60)]
    [InlineData(327, 3971, 2, 6, 70, 25, 6, 70)]
    [InlineData(328, 3981, 2, 0, 60, 20, 6, 70)]
    [InlineData(338, 3341, 2, 6, 70, 25, 6, 70)]
    [InlineData(339, 3351, 2, 0, 60, 20, 6, 70)]
    [InlineData(342, 3381, 3, 12, 80, 30, 12, 80)]
    [InlineData(343, 3391, 3, 6, 70, 25, 12, 80)]
    [InlineData(344, 3401, 3, 12, 80, 30, 12, 80)]
    [InlineData(345, 3411, 3, 6, 70, 25, 12, 80)]
    public async Task PromotionTicketsReachTheCurrentSuccessorWithoutASecondCharge(int type, int id,
        int from, int pg, int level, int rank, int targetPotential, int targetLevel)
    {
        await Seed(from, pg, level, rank, search: 0);
        await AddPotentialTicket(type, id);
        var inventory = ItemIndexContent.Load(PathFor("item-index.json.gz"));
        var closure = HeroClosureContent.Load(PathFor("hero-closure-content.json"), content);
        var skill = SkillContent.Load(PathFor("skill-content.json"));
        var promotion = new HeroPromotionTicketService(accounts, inventory, content, basic, closure, equipment, skill);
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            var hero = Hero(account);
            var state = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            if (type == 315) state["aLv"] = 0;
            foreach (var gear in state["equipments"]!.AsArray()) gear!["opt"] = "";
            if (type is 342 or 344)
            {
                var skills = state["skill"]!.AsArray();
                for (var i = 0; i < 6; i++)
                    if (i != 3) skills[i] = (int)skills[i]! / 100 * 100 + 10;
            }
            hero.DetailsJson = state.ToJsonString();
            return new JsonObject();
        });
        var h = Hero((await Stored())!);
        var successor = content.Heroes[h.CharacterId].Next;
        var result = Assert.IsType<HeroPromotionTicketResult>(await promotion.UseAsync(session, type, 97801, 2, h.CharacterId, "promotion"));
        Assert.Equal(successor, (long)result.Hero["id"]!);
        Assert.Equal(successor, result.Representative);
        Assert.Equal(targetLevel, (int)result.Hero["lv"]!);
        Assert.Equal(targetPotential, (int)result.Hero["pg"]!);
        Assert.Equal(1, result.Ticket.Quantity);
        Assert.Equal(100_000_000, (await Stored())!.Balances.Single(x => x.Resource == "gcoin").Amount);
        Assert.Equal(Json(result), Json(await promotion.UseAsync(session, type, 97801, 2, h.CharacterId, "promotion")));
        Assert.Equal(1, (await Stored())!.Items.Single(x => x.InstanceId == 97801).Quantity);
        Assert.Null(await promotion.UseAsync(session, type, 97801, 2, h.CharacterId, "new request to stale hero"));
    }

    private static Dictionary<string, string> MaterialRequest(string key, params (long Isn, long Quantity)[] selected)
    {
        var p = P(key); p["cnt"] = selected.Sum(x => x.Quantity).ToString();
        p["data"] = B64(string.Join(',', selected.Select(x => $"{x.Isn}-{x.Quantity}"))); return p;
    }

    private async Task<HigherGrowthResult> Enhance(string key)
    {
        var value = JsonNode.Parse(Hero((await Stored())!).DetailsJson)!;
        var row = content.Potentials[$"2:{(int)value["pg"]!}"];
        var material = row.Materials[0];
        var count = (row.SuccessPoints + material.Points - 1) / material.Points;
        return Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "UpgradeHeroPotential",
            MaterialRequest(key, (material.Id, count))));
    }

    [Theory]
    [InlineData(2, 0, 60, 20, 1)]
    [InlineData(3, 6, 70, 25, 7)]
    [InlineData(4, 12, 80, 30, 13)]
    public async Task AllThreePotentialOpeningsUseExistingSearchAndKeepOtherProgress(int tier, int pg, int level, int rank, int expected)
    {
        await Seed(tier, pg, level, rank);
        var before = (await Stored())!; var request = P("open");
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "OpenHeroPotential", request));
        Assert.Equal(expected, (int)result.Hero["pg"]!); Assert.Equal(0, (int)result.Hero["psp"]!);
        Assert.Equal(before.Items.Select(x => x.Quantity), (await Stored())!.Items.Select(x => x.Quantity));
        Assert.Equal(before.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson,
            (await Stored())!.Progress.Single(x => x.Name == "stagePlayInfo").ValueJson);
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "OpenHeroPotential", request)));
        Assert.Equal(987654, (int)result.Hero["cosID"]!); Assert.NotNull(result.Hero["preserved"]);
    }

    [Fact]
    public async Task IncompleteSearchIsNeverInventedByOpening()
    {
        await Seed(search: 99999); var before = Json(await Stored());
        Assert.Null(await service.HandleAsync(session, "OpenHeroPotential", P("search")));
        Assert.Equal(before, Json(await Stored()));
    }

    [Theory]
    [InlineData(2, 1, 60, 20, 2, 62)]
    [InlineData(3, 7, 70, 25, 8, 72)]
    [InlineData(4, 13, 80, 30, 14, 82)]
    public async Task PotentialEnhancementUsesEachCurrentBandAndPersistsCap(int tier, int pg, int level, int rank, int target, int cap)
    {
        await Seed(tier, pg, level, rank);
        var before = (await Stored())!;
        var result = await Enhance("enhance");
        Assert.True(result.Success); Assert.Equal(target, (int)result.Hero["pg"]!); Assert.Equal(cap, (int)result.Hero["mLv"]!);
        Assert.Equal(level, (int)result.Hero["lv"]!); Assert.Equal(0, (int)result.Hero["rpup"]!);
        Assert.Equal(before.Balances.Single(x => x.Resource == "gcoin").Amount
            - content.Potentials[$"2:{pg}"].CoinPerPercent * 100, (long)result.Ugi["gcoin"]!);
        using var reopened = Administration();
        Assert.Equal(cap, (int)JsonNode.Parse(Hero((await reopened.LoadGameAccountAsync(session))!).DetailsJson)!["mLv"]!);
    }

    [Fact]
    public async Task FailureRetainsHalfPointsAndRetryDoesNotRedrawOrSpend()
    {
        await Seed(pg: 1);
        var failing = new HigherGrowthService(accounts, content, equipment, basic, (_, max) => max - 1);
        var request = MaterialRequest("failure", (1140001, 1));
        var result = Assert.IsType<HigherGrowthResult>(await failing.HandleAsync(session, "UpgradeHeroPotential", request));
        Assert.False(result.Success); Assert.Equal(1, (int)result.Hero["pg"]!);
        Assert.Equal(content.Potentials["2:1"].Materials[0].Points / 2, (int)result.Hero["rpup"]!);
        var snapshot = Json(await Stored());
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "UpgradeHeroPotential", request)));
        Assert.Equal(snapshot, Json(await Stored()));
    }

    [Fact]
    public async Task SameMaterialAcrossHistoricalStacksIsConsumedByExactSerial()
    {
        await Seed(pg: 1);
        await accounts.ExecuteAsync<JsonObject>(session, (a, _) =>
        {
            a.Items.Add(new AccountItem { AccountId = a.Id, InstanceId = 9000001, ItemId = 1140001,
                ItemType = 114, Quantity = 5, DetailsJson = "{}" }); return new JsonObject();
        });
        var before = (await Stored())!;
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "UpgradeHeroPotential",
            MaterialRequest("stacks", (9000001, 5), (1140001, 40))));
        Assert.True(result.Success); Assert.Equal(0, result.Items.Single(x => x.InstanceId == 9000001).Quantity);
        Assert.DoesNotContain((await Stored())!.Items, x => x.InstanceId == 9000001);
        Assert.Equal(before.Items.Single(x => x.InstanceId == 1140001).Quantity - 40,
            (await Stored())!.Items.Single(x => x.InstanceId == 1140001).Quantity);
    }

    [Theory]
    [InlineData(2, 2, 60, 20, 62)]
    [InlineData(3, 8, 70, 25, 72)]
    [InlineData(4, 14, 80, 30, 82)]
    public async Task MaterialExperienceReachesCurrentCapWithoutUnlockingNext(int tier, int pg, int level, int rank, int cap)
    {
        await Seed(tier, pg, level, rank);
        await accounts.ExecuteAsync<JsonObject>(session, (a, _) =>
        {
            var h = Hero(a); var v = JsonNode.Parse(h.DetailsJson)!; v["mLv"] = cap; h.DetailsJson = v.ToJsonString();
            return new JsonObject();
        });
        var request = MaterialRequest("level", pg == 14 ? (9982, 100000) : (1000002, 100000));
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "PHUseHeroMap", request));
        Assert.Equal(cap, (int)result.Hero["lv"]!); Assert.Equal(0, (long)result.Hero["exp"]!);
        Assert.Equal(pg, (int)result.Hero["pg"]!); Assert.Equal(100000000, (long)result.Ugi["gcoin"]!);
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "PHUseHeroMap", request)));
    }

    [Fact]
    public async Task OwnAndOtherFragmentsUseDifferentSecondPotentialExperience()
    {
        await Seed(tier: 3, pg: 8, level: 70, rank: 25);
        await accounts.ExecuteAsync<JsonObject>(session, (a, _) =>
        { var h = Hero(a); var v = JsonNode.Parse(h.DetailsJson)!; v["mLv"] = 72; h.DetailsJson = v.ToJsonString(); return new JsonObject(); });
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "PHUseHeroMap",
            MaterialRequest("mixed", (1000002, 1), (1000001, 1))));
        Assert.Equal(123200 + 98560, (long)result.Hero["exp"]!);
    }

    [Theory]
    [InlineData(1, 0, 60, 20, 2)]
    [InlineData(2, 6, 70, 25, 3)]
    public async Task TierUpgradePreservesSkillsCostumeDeckAndOtherFields(int tier, int pg, int level, int rank, int target)
    {
        await Seed(tier, pg, level, rank);
        var before = (await Stored())!;
        var request = P("tier");
        var rule = content.Tiers[$"2:{tier}"];
        request["isn"] = B64(string.Join(',', rule.Materials.Select(x => x.Id)));
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "UpgradeHeroTier", request));
        Assert.Equal(target, content.Heroes[(long)result.Hero["id"]!].Tier);
        Assert.Equal(JsonNode.Parse(Hero(before).DetailsJson)!["skill"]!.AsArray().Select(x => (int)x! % 100),
            result.Hero["skill"]!.AsArray().Select(x => (int)x! % 100));
        Assert.Equal(987654, (int)result.Hero["cosID"]!); Assert.NotNull(result.Hero["preserved"]);
        var profile = JsonNode.Parse((await Stored())!.Progress.Single(x => x.Name == "accountInfo").ValueJson)!;
        Assert.Equal((long)result.Hero["id"]!, (long)profile["heroID"]![0]!);
        Assert.Equal((long)result.Hero["id"]!, (long)profile["repHeroId"]!);
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "UpgradeHeroTier", request)));
        Assert.Equal(100000000 - rule.Coin, (long)result.Ugi["gcoin"]!);
        using var reopened = Administration();
        Assert.Equal((long)result.Hero["id"]!, Hero((await reopened.LoadGameAccountAsync(session))!).CharacterId);
    }

    [Fact]
    public async Task TierThreeHulkUpgradesToTierFourWithCurrentPrerequisitesAndPersists()
    {
        // Mirrors the read-only state observed on development account 2 without
        // touching its live database: T3 Hulk, level/cap 80, potential 12, gear 30.
        await Seed(tier: 3, pg: 12, level: 80, rank: 30);
        await SetTierFourReadyHulkSkills();
        var before = (await Stored())!;
        var rule = content.Tiers["2:3"];
        var request = P("hulk-t4");
        request["isn"] = B64(string.Join(',', rule.Materials.Select(x => x.Id)));

        var result = Assert.IsType<HigherGrowthResult>(
            await service.HandleAsync(session, "UpgradeHeroTier", request));

        Assert.Equal(1000246, (long)result.Hero["id"]!);
        Assert.Equal(80, (int)result.Hero["lv"]!);
        Assert.Equal(80, (int)result.Hero["mLv"]!);
        Assert.Equal(12, (int)result.Hero["pg"]!);
        Assert.Equal(new[] { 100020110, 100020210, 100020310, 100023101, 100020510, 100022610 },
            result.Hero["skill"]!.AsArray().Select(x => (int)x!).ToArray());
        Assert.Equal(100000000 - rule.Coin, (long)result.Ugi["gcoin"]!);
        Assert.Equal(100000 - 1000, (long)result.Items.Single(x => x.InstanceId == 1330001).Quantity);
        var state = (await Stored())!;
        Assert.DoesNotContain(state.Characters, x => x.CharacterId == 1000236);
        Assert.Contains(state.Characters, x => x.CharacterId == 1000246);
        Assert.Equal(1000246, (long)JsonNode.Parse(state.Progress.Single(x => x.Name == "accountInfo").ValueJson)!["repHeroId"]!);
        Assert.Equal(Json(result), Json(await service.HandleAsync(session, "UpgradeHeroTier", request)));
        using var reopened = Administration();
        Assert.Equal(1000246, Hero((await reopened.LoadGameAccountAsync(session))!).CharacterId);
        Assert.Equal(Json(result), Json(await service.HandleAsync(
            await reopened.OpenSelectedSessionAsync(), "UpgradeHeroTier", request)));
        Assert.Equal(1000236, Hero(before).CharacterId);
    }

    [Theory]
    [InlineData("level", 79)]
    [InlineData("cap", 81)]
    [InlineData("potential", 11)]
    [InlineData("gear", 25)]
    [InlineData("skill", 100020109)]
    public async Task TierFourRejectsIncompleteCurrentClientPrerequisitesWithoutMutation(string field, int value)
    {
        await Seed(tier: 3, pg: 12, level: 80, rank: 30);
        await SetTierFourReadyHulkSkills();
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            var hero = Hero(account);
            var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            switch (field)
            {
                case "level": hero.Level = value; break;
                case "cap": details["mLv"] = value; hero.DetailsJson = details.ToJsonString(); break;
                case "potential": details["pg"] = value; hero.DetailsJson = details.ToJsonString(); break;
                case "gear":
                    details["equipments"]![0]!["id"] = equipment.Equipment.Values
                        .Single(x => x.Group == 2 && x.Slot == 1 && x.Rank == value).Id;
                    hero.DetailsJson = details.ToJsonString();
                    break;
                case "skill":
                    details["skill"]![0] = value;
                    hero.DetailsJson = details.ToJsonString();
                    break;
            }
            return new JsonObject();
        });
        var before = Json(await Stored());
        var rule = content.Tiers["2:3"];
        var request = P("hulk-t4-" + field);
        request["isn"] = B64(string.Join(',', rule.Materials.Select(x => x.Id)));
        Assert.Null(await service.HandleAsync(session, "UpgradeHeroTier", request));
        Assert.Equal(before, Json(await Stored()));
    }

    [Fact]
    public async Task TierFourAwakenedHeroKeepsTheAppendedAwakenSkill()
    {
        var form = content.Heroes.Values.Single(x => x.Group == 9 && x.Tier == 3 && x.Grade == 6 && x.Uniform == 0);
        Assert.Equal(1, form.PotentialAwaken);
        await accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
        {
            account.Characters.Clear(); account.Items.Clear();
            var details = basic.Summons[9].Hero.DeepClone().AsObject();
            foreach (var field in new[] { "id", "lv", "exp" }) details.Remove(field);
            details["grade"] = 6; details["aLv"] = 6; details["pg"] = 12;
            details["mLv"] = 80; details["psp"] = 0; details["rpup"] = 0;
            details["skill"] = new JsonArray(form.Skills.Take(6).Select((id, i) =>
                (JsonNode)JsonValue.Create(id - id % 100 + (i == 3 ? 1 : 10))!).Append(
                JsonValue.Create(form.Skills[8] - form.Skills[8] % 100 + 6)).ToArray());
            foreach (var gear in details["equipments"]!.AsArray())
                gear!["id"] = equipment.Equipment.Values.Single(x => x.Group == 9 && x.Rank == 30
                    && x.Slot == (int)gear["type"]!).Id;
            account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id,
                Level = 80, DetailsJson = details.ToJsonString() });
            var profile = JsonNode.Parse(account.Progress.Single(x => x.Name == "accountInfo").ValueJson)!.AsObject();
            profile["heroID"]![0] = form.Id; profile["repHeroId"] = form.Id;
            account.Progress.Single(x => x.Name == "accountInfo").ValueJson = profile.ToJsonString();
            account.Balances.Single(x => x.Resource == "gcoin").Amount = 10000000;
            var rule = content.Tiers["9:3"];
            for (var i = 0; i < rule.Materials.Count; i++)
            {
                var material = rule.Materials[i];
                account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 9100 + i,
                    ItemId = material.Id, ItemType = material.Type, Quantity = material.Quantity,
                    DetailsJson = "{\"lockYN\":0}" });
            }
            return new JsonObject();
        });
        var rule = content.Tiers["9:3"];
        var request = new Dictionary<string, string> { ["heroGroupID"] = "9", ["cKey"] = "awake-t4",
            ["isn"] = B64(string.Join(',', Enumerable.Range(0, rule.Materials.Count).Select(i => 9100 + i))) };
        var result = Assert.IsType<HigherGrowthResult>(await service.HandleAsync(session, "UpgradeHeroTier", request));
        Assert.Equal(form.Next, (long)result.Hero["id"]!);
        Assert.Equal(form.Skills[8] - form.Skills[8] % 100 + 6, (int)result.Hero["skill"]![6]!);
        Assert.Equal(7, result.Hero["skill"]!.AsArray().Count);
    }

    [Fact]
    public async Task TierFourReceiptWriteFailureRollsBackThenSucceeds()
    {
        await Seed(tier: 3, pg: 12, level: 80, rank: 30);
        await SetTierFourReadyHulkSkills();
        var rule = content.Tiers["2:3"];
        var request = P("hulk-t4-fault");
        request["isn"] = B64(string.Join(',', rule.Materials.Select(x => x.Id)));
        var before = Json(await Stored());
        await using var db = factory.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailTierFour BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'tier four receipt fault'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.HandleAsync(session, "UpgradeHeroTier", request));
        Assert.Equal(before, Json(await Stored()));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailTierFour;");
        Assert.Equal(1000246, (long)(await service.HandleAsync(session, "UpgradeHeroTier", request))!.Hero["id"]!);
    }

    private Task<JsonObject?> SetTierFourReadyHulkSkills() => accounts.ExecuteAsync<JsonObject>(session, (account, _) =>
    {
        var hero = Hero(account);
        var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
        details["skill"] = new JsonArray(100020110, 100020210, 100020310, 100023101, 100020510, 100022610);
        hero.DetailsJson = details.ToJsonString();
        return new JsonObject();
    });

    [Fact]
    public async Task ReceiptFailureRollsBackAndAccountsStayIsolated()
    {
        await Seed(pg: 1);
        var otherId = await accounts.CreateAsync("Other"); await accounts.SelectAsync(otherId);
        var other = await accounts.OpenSelectedSessionAsync(); var untouched = Json(await accounts.LoadGameAccountAsync(other));
        var before = Json(await Stored());
        await using var db = factory.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailHigher BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'higher fault'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => Enhance("failure"));
        Assert.Equal(before, Json(await Stored()));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailHigher;");
        await Enhance("failure"); Assert.Equal(untouched, Json(await accounts.LoadGameAccountAsync(other)));
    }

    [Fact]
    public async Task TierReplacementAndAgentProgressRollBackOnReceiptWriteFailure()
    {
        await Seed(tier: 1);
        var request = P("tier-fault"); request["isn"] = B64(string.Join(',', content.Tiers["2:1"].Materials.Select(x => x.Id)));
        var before = Json(await Stored());
        await using var db = factory.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailTier BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'tier fault'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.HandleAsync(session, "UpgradeHeroTier", request));
        Assert.Equal(before, Json(await Stored()));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailTier;");
        Assert.NotNull(await service.HandleAsync(session, "UpgradeHeroTier", request));
    }

    [Fact]
    public async Task ConcurrentSameRequestHasOneChargeAndResetKeepsRecoverableBackup()
    {
        await Seed(pg: 1);
        var row = content.Potentials["2:1"]; var material = row.Materials[0];
        var request = MaterialRequest("concurrent", (material.Id, (row.SuccessPoints + material.Points - 1) / material.Points));
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => service.HandleAsync(session, "UpgradeHeroPotential", request)));
        Assert.All(results, x => Assert.Equal(Json(results[0]), Json(x)));
        Assert.Equal(100000000 - row.CoinPerPercent * 100, (long)results[0]!.Ugi["gcoin"]!);
        var backup = await accounts.ResetAsync(session.AccountId);
        await using var restored = new GameDbContext(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite($"Data Source={backup};Pooling=False").Options);
        Assert.Single(await restored.HeroGrowthReceipts.ToListAsync());
        Assert.Null(await service.HandleAsync(session, "UpgradeHeroPotential", request));
    }

    [Fact]
    public async Task AllNewReceiptKindsSurviveDownUpMigration()
    {
        await service.HandleAsync(session, "OpenHeroPotential", P("open")); await Enhance("enhance");
        await service.HandleAsync(session, "PHUseHeroMap", MaterialRequest("level", (1000002, 1)));
        await Seed(tier: 1);
        var request = P("tier"); request["isn"] = B64(string.Join(',', content.Tiers["2:1"].Materials.Select(x => x.Id)));
        await service.HandleAsync(session, "UpgradeHeroTier", request);
        await using var db = factory.CreateDbContext();
        var before = await db.HeroGrowthReceipts.OrderBy(x => x.RequestKey).Select(x => x.ValueJson).ToListAsync();
        Assert.Equal(4, before.Count);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261216052603_StoryRunReceipts");
        await migrator.MigrateAsync();
        Assert.Equal(before, await db.HeroGrowthReceipts.OrderBy(x => x.RequestKey).Select(x => x.ValueJson).ToListAsync());
    }

    public Task DisposeAsync() { accounts.Dispose(); SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); return Task.CompletedTask; }
    private sealed class Factory(DbContextOptions<GameDbContext> options) : IDbContextFactory<GameDbContext>
    { public GameDbContext CreateDbContext() => new(options); }
    private sealed class FixedTime : TimeProvider
    { public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(1797426000); }
}
