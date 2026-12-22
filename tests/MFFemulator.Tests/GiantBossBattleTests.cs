using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.GiantBoss;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    private const int GiantBossDailyTaskId = 1018170;

    [Fact]
    public async Task GiantBossRotationsAlwaysHaveFiveDisplayableCardsForEveryDifficulty()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start(new FixedClock(DateTimeOffset.Parse("2026-12-21T12:00:00Z")));
        var battles = server.Services.GetRequiredService<GiantBossBattleService>();
        var content = server.Services.GetRequiredService<GiantBossContent>();
        var heroes = server.Services.GetRequiredService<HigherGrowthContent>().Heroes.Values;
        var monday = DateTimeOffset.Parse("2026-12-21T12:00:00Z");
        foreach (var difficulty in content.Difficulties.Values)
        {
            var cards = heroes.Where(h => h.Visible && h.Grade == difficulty.SynergyGrade &&
                h.Tier == difficulty.SynergyTier).Select(h => (h.Group, h.Uniform)).ToHashSet();
            var candidates = cards.Where(card => card.Uniform == 0).Select(card => card.Group).ToHashSet();
            var seen = new HashSet<int>();
            Assert.NotEmpty(candidates);
            // Include enough weeks for every group and one wrap, including natural higher-tier heroes.
            for (var week = 0; week <= candidates.Count / content.BonusHeroes.Count + 1; week++)
            {
                var rotation = battles.WeeklyBonusHeroes(difficulty.Difficulty, monday.AddDays(7 * week).ToUnixTimeSeconds());
                Assert.Equal(5, rotation.Distinct().Count());
                Assert.All(rotation, group => Assert.Contains((group, 0), cards));
                seen.UnionWith(rotation);
            }
            Assert.True(candidates.SetEquals(seen));
            foreach (var form in heroes.Where(h => h.Visible && seen.Contains(h.Group)))
                Assert.Contains((form.Group, form.Uniform), cards);
        }
    }

    [Fact]
    public async Task GiantBossChargesAfterRoomAdmissionAndRefundsVerifiedLossOnceAcrossRestart()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(new(2026, 12, 19, 14, 0, 0, TimeSpan.Zero));
        var rooms = new GiantBossRoomFixture();
        GiantBossStarted started;
        GameSession session;
        long accountId;
        int raidId;
        await using (var server = fixture.Start(clock))
        {
            var admin = Admin(server);
            accountId = await admin.CreateAsync("Solo giant boss");
            await admin.SelectAsync(accountId);
            session = await admin.OpenSelectedGameSessionAsync();
            await SetGiantBossFixtureBalances(admin, session);
            var service = GiantBossBattle(server.Services, rooms);
            raidId = SoloRaid(server.Services, 7, 4).Id;

            Assert.Null(await service.StartAsync(session.Binding, "ready-match"));
            Assert.Equal((250, 500), GiantBossBalances(await Read(admin, session)));
            rooms.Admit(session.Binding, "ready-match", new(raidId, [1], 2));

            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER giant_boss_start_fault BEFORE INSERT ON StoryRuns
                    BEGIN SELECT RAISE(ABORT, 'fixture rollback'); END
                    """);
            await Assert.ThrowsAsync<DbUpdateException>(() => service.StartAsync(session.Binding, "ready-match"));
            Assert.Equal((250, 500), GiantBossBalances(await Read(admin, session)));
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER giant_boss_start_fault");

            started = Assert.IsType<GiantBossStarted>(await service.StartAsync(session.Binding, "ready-match"));
            Assert.Equal(25, started.EnergySpent);
            Assert.Equal(80, started.BurningPointsSpent);
            Assert.Equal((225, 420), GiantBossBalances(await Read(admin, session)));
            Assert.Equal(started.GameKey, (await service.StartAsync(session.Binding, "ready-match"))?.GameKey);
            Assert.Null(await service.FinishAsync(session.Binding, started.GameKey));
        }

        await using var reopened = fixture.Start(clock);
        var accounts = Admin(reopened);
        var resumed = await accounts.OpenSelectedGameSessionAsync();
        var battles = GiantBossBattle(reopened.Services, rooms);
        rooms.Complete(resumed.Binding, "ready-match", new(GiantBossOutcome.Defeat, [1]));
        var finished = Assert.IsType<GiantBossFinished>(await battles.FinishAsync(resumed.Binding, started.GameKey));
        Assert.Equal(GiantBossOutcome.Defeat, finished.Outcome);
        Assert.Equal(80, finished.RefundedBurningPoints);
        Assert.Null(finished.ShieldExperience);
        Assert.Empty(finished.Cycles);
        Assert.Equal((225, 500), GiantBossBalances(await Read(accounts, resumed)));
        var achievements = reopened.Services.GetRequiredService<DailyAchievements>();
        Assert.Equal(0, achievements.Progress(await Read(accounts, resumed), clock.Now.ToUnixTimeSeconds())
            .Single(row => row.Id == GiantBossDailyTaskId).Count);

        rooms.Complete(resumed.Binding, "ready-match", new(GiantBossOutcome.Victory, [1]));
        Assert.Equal(JsonSerializer.Serialize(finished), JsonSerializer.Serialize(await battles.FinishAsync(resumed.Binding, started.GameKey)));
        Assert.Equal((225, 500), GiantBossBalances(await Read(accounts, resumed)));

        var otherId = await accounts.CreateAsync("Other solo giant boss player");
        await accounts.SelectAsync(otherId);
        var other = await accounts.OpenSelectedGameSessionAsync();
        Assert.Null(await battles.StartAsync(other.Binding, "ready-match"));
        Assert.Null(await battles.FinishAsync(other.Binding, started.GameKey));

        await accounts.SelectAsync(accountId);
        rooms.Admit(resumed.Binding, "cancelled", new(raidId, [1], 1));
        var cancelled = Assert.IsType<GiantBossStarted>(await battles.StartAsync(resumed.Binding, "cancelled"));
        rooms.Complete(resumed.Binding, "cancelled", new(GiantBossOutcome.Cancelled, []));
        Assert.Equal(40, (await battles.FinishAsync(resumed.Binding, cancelled.GameKey))?.RefundedBurningPoints);
        Assert.Equal((200, 500), GiantBossBalances(await Read(accounts, resumed)));
        Assert.Equal(0, achievements.Progress(await Read(accounts, resumed), clock.Now.ToUnixTimeSeconds())
            .Single(row => row.Id == GiantBossDailyTaskId).Count);

        await accounts.ResetAsync(accountId);
        await accounts.SelectAsync(accountId);
        var reset = await accounts.OpenSelectedGameSessionAsync();
        Assert.Null(await battles.FinishAsync(reset.Binding, started.GameKey));
        Assert.Null(await battles.StartAsync(reset.Binding, "ready-match"));
    }

    [Fact]
    public async Task GiantBossVictoryDeliversConfiguredCyclesAndLimitsWithActualBonusDeployment()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(new(2026, 12, 20, 14, 59, 59, TimeSpan.Zero));
        await using var server = fixture.Start(clock);
        var accounts = Admin(server);
        await accounts.SelectAsync(await accounts.CreateAsync("Giant boss weekly rewards"));
        var session = await accounts.OpenSelectedGameSessionAsync();
        await SetGiantBossFixtureBalances(accounts, session);
        var rooms = new GiantBossRoomFixture();
        var battles = GiantBossBattle(server.Services, rooms, bound => bound == 100 ? 0 : bound - 1);
        var content = server.Services.GetRequiredService<GiantBossContent>();
        var now = clock.Now.ToUnixTimeSeconds();
        var achievements = server.Services.GetRequiredService<DailyAchievements>();
        async Task<int> ClearsForAchievement() => achievements.Progress(await Read(accounts, session), clock.Now.ToUnixTimeSeconds())
            .Single(row => row.Id == GiantBossDailyTaskId).Count;
        var weekly = battles.WeeklyBonusHeroes(1, now);
        Assert.Equal(5, weekly.Distinct().Count());
        Assert.Equal(weekly, battles.WeeklyBonusHeroes(1, now - 1));
        Assert.False(weekly.SequenceEqual(battles.WeeklyBonusHeroes(1, now + 1)));
        var growth = server.Services.GetRequiredService<HigherGrowthContent>();
        var hero = growth.Heroes.Values.First(row => row.Group == weekly[0] && row.Tier >= 2 && row.Grade == 6 && row.MaximumLevel >= 60);
        await accounts.ExecuteAsync(session.Binding, (account, _) =>
        {
            var member = account.Characters.SingleOrDefault(row => row.CharacterId == hero.Id);
            if (member is null)
            {
                member = new AccountCharacter { AccountId = account.Id, CharacterId = hero.Id, DetailsJson = "{}" };
                account.Characters.Add(member);
            }
            var details = JsonNode.Parse(member.DetailsJson)!.AsObject();
            details["gid"] = hero.Group;
            details["aLv"] = 6;
            member.DetailsJson = details.ToJsonString();
            member.Level = 60;
            return account;
        });
        var accountBefore = await Read(accounts, session);
        var alternative = accountBefore.Characters.Select(row => (int?)JsonNode.Parse(row.DetailsJson)?["gid"])
            .First(group => group.HasValue && group.Value != hero.Group)!.Value;
        var raid = SoloRaid(server.Services, 1, 1);
        var table = content.Rewards[raid.RewardGroup].ToArray();
        var bonusLimits = table.Where(row => row.Label == 1).Select(row => row.Limit).Distinct().ToArray();
        Assert.NotEmpty(bonusLimits);

        rooms.Admit(session.Binding, "bonus-benched", new(raid.Id, [hero.Group, alternative], 1));
        var first = Assert.IsType<GiantBossStarted>(await battles.StartAsync(session.Binding, "bonus-benched"));
        Assert.Contains(hero.Group, first.EligibleBonusHeroes);
        Assert.Equal(0, await ClearsForAchievement());
        rooms.Complete(session.Binding, "bonus-benched", new(GiantBossOutcome.Victory, [alternative]));
        var normal = Assert.IsType<GiantBossFinished>(await battles.FinishAsync(session.Binding, first.GameKey));
        Assert.Equal(250, normal.ShieldExperience?.Added);
        Assert.Equal(1, await ClearsForAchievement());
        Assert.Equal(new[] { 0, 1 }, normal.Cycles.Select(row => row.Number));
        Assert.All(bonusLimits, limit => Assert.False(normal.DailyRewardCounts.ContainsKey(limit)));
        var coin = table.Single(row => row.Reward.Type == 3);
        Assert.All(normal.Cycles, cycle => Assert.Contains(cycle.Rewards, reward => reward.Type == 3 && reward.Quantity == coin.Maximum));
        Assert.Equal((225, 465), GiantBossBalances(await Read(accounts, session)));

        rooms.Admit(session.Binding, "bonus-deployed", new(raid.Id, [hero.Group], 1));
        var second = Assert.IsType<GiantBossStarted>(await battles.StartAsync(session.Binding, "bonus-deployed"));
        rooms.Complete(session.Binding, "bonus-deployed", new(GiantBossOutcome.Victory, [hero.Group]));
        var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER giant_boss_settlement_fault BEFORE UPDATE ON StoryRuns
                BEGIN SELECT RAISE(ABORT, 'settlement fixture rollback'); END
                """);
        var afterStart = await Read(accounts, session);
        await Assert.ThrowsAsync<DbUpdateException>(() => battles.FinishAsync(session.Binding, second.GameKey));
        var rolledBack = await Read(accounts, session);
        Assert.True(JsonNode.DeepEquals(Saved(afterStart, "giantBossRewards"), Saved(rolledBack, "giantBossRewards")));
        Assert.True(JsonNode.DeepEquals(Saved(afterStart, "accountInfo"), Saved(rolledBack, "accountInfo")));
        Assert.Equal(afterStart.Items.Select(item => (item.InstanceId, item.Quantity)),
            rolledBack.Items.Select(item => (item.InstanceId, item.Quantity)));
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER giant_boss_settlement_fault");

        var bonus = Assert.IsType<GiantBossFinished>(await battles.FinishAsync(session.Binding, second.GameKey));
        Assert.All(bonusLimits, limit => Assert.Equal(1, bonus.DailyRewardCounts[limit]));
        Assert.All(bonus.DailyRewardCounts, count => Assert.InRange(count.Value, 1, content.RewardLimits[count.Key]));
        Assert.Equal(JsonSerializer.Serialize(bonus), JsonSerializer.Serialize(await battles.FinishAsync(session.Binding, second.GameKey)));
        var expectedCoins = normal.Cycles.Concat(bonus.Cycles).SelectMany(cycle => cycle.Rewards)
            .Where(reward => reward.Type == 3).Sum(reward => reward.Quantity);
        Assert.Equal(expectedCoins, (await Read(accounts, session)).Balances.Single(row => row.Resource == "gcoin").Amount -
            accountBefore.Balances.Single(row => row.Resource == "gcoin").Amount);

        clock.Now = clock.Now.AddSeconds(1);
        await battles.FinishAsync(session.Binding, second.GameKey);
        Assert.Equal(0, await ClearsForAchievement());
        var monday = SoloRaid(server.Services, 2, 1);
        rooms.Admit(session.Binding, "monday", new(monday.Id, [alternative], 0));
        var nextDay = Assert.IsType<GiantBossStarted>(await battles.StartAsync(session.Binding, "monday"));
        rooms.Complete(session.Binding, "monday", new(GiantBossOutcome.Victory, [alternative]));
        Assert.Single((await battles.FinishAsync(session.Binding, nextDay.GameKey))!.Cycles);
        Assert.Equal(2, Saved(await Read(accounts, session), "giantBossRewards").AsObject().Count);
        Assert.Equal(1, await ClearsForAchievement());
    }

    private static GiantBossBattleService GiantBossBattle(IServiceProvider services, IGiantBossSoloRooms rooms, Func<int, int>? draw = null) =>
        new(services.GetRequiredService<IStoryAccountStore>(), rooms, services.GetRequiredService<GiantBossContent>(),
            services.GetRequiredService<HigherGrowthContent>(), services.GetRequiredService<RewardInventory>(),
            services.GetRequiredService<ShieldProgression>(), services.GetRequiredService<StageCollectionService>(),
            services.GetRequiredService<FuturePassService>(), draw);

    private static GiantBossStage SoloRaid(IServiceProvider services, int day, int difficulty) =>
        services.GetRequiredService<GiantBossContent>().Stages.Values.Single(stage =>
            stage.Day == day && stage.Difficulty == difficulty && stage.Participants == 1);

    private static async Task SetGiantBossFixtureBalances(AccountAdministration accounts, GameSession session) =>
        await accounts.ExecuteAsync(session.Binding, (account, _) =>
        {
            account.Balances.Single(row => row.Resource == "ge").Amount = 250;
            account.Balances.Single(row => row.Resource == "gbp").Amount = 500;
            UseDailyAchievementRoster(account, GiantBossDailyTaskId);
            return account;
        });

    private static (long Energy, long BurningPoints) GiantBossBalances(Account account) =>
        (account.Balances.Single(row => row.Resource == "ge").Amount, account.Balances.Single(row => row.Resource == "gbp").Amount);

    private sealed class GiantBossRoomFixture : IGiantBossSoloRooms
    {
        private readonly Dictionary<(long AccountId, int Generation, string MatchId), GiantBossRoomAdmission> admissions = new();
        private readonly Dictionary<(long AccountId, int Generation, string MatchId), GiantBossRoomResult> results = new();

        public void Admit(AccountSession session, string matchId, GiantBossRoomAdmission admission) =>
            admissions[(session.AccountId, session.Generation, matchId)] = admission;

        public void Complete(AccountSession session, string matchId, GiantBossRoomResult result) =>
            results[(session.AccountId, session.Generation, matchId)] = result;

        public ValueTask<GiantBossRoomAdmission?> ReadAdmissionAsync(AccountSession session, string matchId, CancellationToken token) =>
            ValueTask.FromResult(admissions.GetValueOrDefault((session.AccountId, session.Generation, matchId)));

        public ValueTask<GiantBossRoomResult?> ReadResultAsync(AccountSession session, string matchId, CancellationToken token) =>
            ValueTask.FromResult(results.GetValueOrDefault((session.AccountId, session.Generation, matchId)));
    }
}
