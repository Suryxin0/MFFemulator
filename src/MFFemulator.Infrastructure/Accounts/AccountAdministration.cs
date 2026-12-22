using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using MFFemulator.Game.Characters;
using MFFemulator.Game.CinematicBattle;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.ZombieSurvival;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Social;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Infrastructure.Content;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

public sealed partial class AccountAdministration(
    IDbContextFactory<GameDbContext> contexts,
    AccountTemplate template,
    TimeProvider clock,
    string backupDirectory,
    EpicQuestActivities? epicActivities = null, BurningRecovery? burning = null,
    DailyAchievementContent? dailyAchievements = null, PopularityRanking? popularity = null,
    AchievementContent? achievements = null, GuidedTaskContent? guidedTasks = null,
    PassContent? passContent = null, TimedActivityContent? timedActivities = null) : IAccountAdministration, IGameAccountStore,
    IStoryAccountStore, IHeroGrowthAccountStore, IGameMasterStore, IZombieAccountStore, ICinematicAccountStore,
    IAllianceAccountStore, IFriendshipStore, IDisposable
{
    // Known compatibility fields for partial pre-import saves. Adding another
    // fragment to the new-account template must not extend old-account defaults.
    private static readonly HashSet<string> LegacyDisplayFields = new(StringComparer.Ordinal)
    {
        "accountInfo", "ugi", "aro", "stagePlayInfo", "cardContents",
        "tutorials", "introTutorialSkip", "afterTutorialBranch", "maxis"
    };
    private static readonly HashSet<string> LegacyGameplayFields = new(StringComparer.Ordinal)
    {
        "accountInfo", "ugi", "aro", "stagePlayInfo"
    };

    // Administration writes, session creation and pre-reset backups share this process-local gate.
    private readonly SemaphoreSlim mutationGate = new(1, 1);

    private void SettleResources(Account account, long now)
    {
        EnergyRecovery.Settle(account, now);
        burning?.Settle(account, now);
    }

    public async Task<IReadOnlyList<AccountSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Accounts.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new AccountSummary(
                x.Id, x.Label, x.TemplateId, x.CreatedAt, x.Generation,
                x.Characters.Count, x.Items.Count,
                db.ServerStates.Any(s => s.SelectedAccountId == x.Id)))
            .ToListAsync(cancellationToken);
    }

    public async Task<AgentRankEntry[]> ReadAgentRanksAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var rows = await db.Accounts.AsNoTracking().Select(x => new
        {
            x.Id,
            Agent = x.Progress.Where(p => p.Name == "aro").Select(p => p.ValueJson).SingleOrDefault(),
            Profile = x.Progress.Where(p => p.Name == "accountInfo").Select(p => p.ValueJson).SingleOrDefault(),
            Nickname = x.Progress.Where(p => p.Name == PlayerProfile.NicknameFragment).Select(p => p.ValueJson).SingleOrDefault(),
        }).ToListAsync(cancellationToken);
        return AgentRanking.Order(rows.Where(x => x.Agent is not null).Select(x =>
        {
            var agent = JsonNode.Parse(x.Agent!)!;
            var profile = x.Profile is null ? null : JsonNode.Parse(x.Profile);
            return new AgentRankSource(x.Id, (int)agent["aglv"]!, (int)agent["aggr"]!,
                (long?)profile?["repHeroId"] ?? 0, PlayerProfile.Nickname(x.Id, x.Nickname));
        }));
    }

    public async Task<long> CreateAsync(string label, CancellationToken cancellationToken = default)
    {
        label = NormalizeLabel(label);
        await mutationGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            var account = new Account
            {
                Label = label,
                TemplateId = template.Id,
                CreatedAt = now,
                UpdatedAt = now
            };
            ApplyTemplate(account, now);
            db.Accounts.Add(account);
            await db.SaveChangesAsync(cancellationToken);
            var state = await db.ServerStates.SingleAsync(cancellationToken);
            state.SelectedAccountId ??= account.Id;
            AddEvent(db, account.Id, "create", template.Id);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return account.Id;
        }
        finally
        {
            mutationGate.Release();
        }
    }

    public async Task RenameAsync(long accountId, string label, CancellationToken cancellationToken = default)
    {
        label = NormalizeLabel(label);
        await mutationGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            var account = await FindAsync(db, accountId, cancellationToken);
            account.Label = label;
            account.UpdatedAt = clock.GetUtcNow().ToUnixTimeSeconds();
            AddEvent(db, accountId, "rename", label);
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            mutationGate.Release();
        }
    }

    public async Task SelectAsync(long accountId, CancellationToken cancellationToken = default)
    {
        await mutationGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            await FindAsync(db, accountId, cancellationToken);
            var state = await db.ServerStates.SingleAsync(cancellationToken);
            state.SelectedAccountId = accountId;
            AddEvent(db, accountId, "select", "next-login");
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            mutationGate.Release();
        }
    }

    public async Task<string> ResetAsync(long accountId, CancellationToken cancellationToken = default)
    {
        await mutationGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            var account = await db.Accounts.AsSplitQuery().Include(x => x.Balances).Include(x => x.Characters)
                .Include(x => x.Items).Include(x => x.Progress)
                .SingleOrDefaultAsync(x => x.Id == accountId, cancellationToken)
                ?? throw new KeyNotFoundException("账号不存在。");
            var backup = await BackupAsync(db, accountId, cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            var season = ZombieSeason.At(now);
            if (season.Playing)
                await db.ZombieStandings.Where(row => row.AccountId == accountId && row.Generation == account.Generation &&
                    row.Season == season.Key).ExecuteDeleteAsync(cancellationToken);
            db.RemoveRange(account.Balances);
            db.RemoveRange(account.Characters);
            db.RemoveRange(account.Items);
            db.RemoveRange(account.Progress);
            await db.StoryRuns.Where(x => x.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
            await db.HeroGrowthReceipts.Where(x => x.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
            await db.Sessions.Where(x => x.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            ApplyTemplate(account, now);
            account.Generation++;
            account.TemplateId = template.Id;
            account.UpdatedAt = now;
            AddEvent(db, accountId, "reset", Path.GetFileName(backup));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return backup;
        }
        finally
        {
            mutationGate.Release();
        }
    }

    public async Task<AccountSession> OpenSelectedSessionAsync(CancellationToken cancellationToken = default)
        => (await OpenSelectedGameSessionAsync(cancellationToken)).Binding;

    public async Task<GameSession> OpenSelectedGameSessionAsync(CancellationToken cancellationToken = default)
    {
        await mutationGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            var state = await db.ServerStates.SingleAsync(cancellationToken);
            var accountId = state.SelectedAccountId ?? throw new InvalidOperationException("请先创建并选择账号。");
            var account = await db.Accounts.Include(x => x.Balances)
                .Include(x => x.Progress.Where(p => p.Name == "energyRecovery" || p.Name == BurningRecovery.State))
                .AsSplitQuery().SingleAsync(x => x.Id == accountId, cancellationToken);
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            SettleResources(account, now);
            var session = new StoredSession
            {
                Token = RandomHex(11),
                AccountId = account.Id,
                Generation = account.Generation,
                CreatedAt = now,
                PacketKey = RandomHex(8),
                ClientId = RandomHex(16),
                ApkToken = RandomHex(8),
                TicketKey = RandomHex(4)
            };
            db.Sessions.Add(session);
            await db.SaveChangesAsync(cancellationToken);
            return new GameSession(
                new AccountSession(session.Token, session.AccountId, session.Generation),
                session.PacketKey, session.ClientId, session.ApkToken, session.TicketKey);
        }
        finally
        {
            mutationGate.Release();
        }
    }

    public async Task<AccountSession?> ResolveSessionAsync(string token, CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Sessions.Where(x => x.Token == token)
            .Join(db.Accounts, s => new { s.AccountId, s.Generation },
                a => new { AccountId = a.Id, a.Generation },
                (s, a) => new AccountSession(s.Token, a.Id, a.Generation))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<GameSession?> ResolveGameSessionAsync(string token, CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Sessions.Where(x => x.Token == token && x.PacketKey != "")
            .Join(db.Accounts, s => new { s.AccountId, s.Generation },
                a => new { AccountId = a.Id, a.Generation },
                (s, a) => new GameSession(
                    new AccountSession(s.Token, a.Id, a.Generation),
                    s.PacketKey, s.ClientId, s.ApkToken, s.TicketKey))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<Account?> LoadGameAccountAsync(AccountSession binding, CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var valid = await db.Sessions.AnyAsync(x => x.Token == binding.Token
            && x.AccountId == binding.AccountId && x.Generation == binding.Generation && x.PacketKey != "",
            cancellationToken);
        if (!valid) return null;
        var account = await db.Accounts.AsNoTracking().AsSplitQuery()
            .Include(x => x.Balances).Include(x => x.Characters).Include(x => x.Items).Include(x => x.Progress)
            .SingleOrDefaultAsync(x => x.Id == binding.AccountId && x.Generation == binding.Generation, cancellationToken);
        if (account is null) return null;

        SettleResources(account, clock.GetUtcNow().ToUnixTimeSeconds());
        // Read projection only; these are not historical player facts.
        account.Progress.AddRange(MissingProgressDefaults(account, LegacyDisplayFields));
        // A legacy save may have only proven clear records. Keep the existing
        // wire display shape without importing captured daily/weekly counters.
        if (account.Progress.SingleOrDefault(x => x.Name == "stagePlayInfo") is { } stage
            && JsonNode.Parse(stage.ValueJson) is JsonObject { Count: 1 } savedStage
            && savedStage["stageClearInfo"] is JsonArray
            && template.Progress.SingleOrDefault(x => x.Name == stage.Name) is { } stageDisplay)
        {
            var projection = JsonNode.Parse(stageDisplay.ValueJson)!.AsObject();
            projection["stageClearInfo"] = savedStage["stageClearInfo"]!.DeepClone();
            stage.ValueJson = projection.ToJsonString();
        }
        await transaction.CommitAsync(cancellationToken);
        return account;
    }

    private static string RandomHex(int byteCount) =>
        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(byteCount));

    public Task<T?> ExecuteAsync<T>(AccountSession session, Func<Account, long, T?> operation,
        CancellationToken cancellationToken = default) where T : class =>
        ExecuteTransactionAsync<T>(session, (account, _, now, _) => Task.FromResult(operation(account, now)), cancellationToken);

    public Task<T?> ExecuteStoryAsync<T>(AccountSession session,
        Func<Account, IStoryRunStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class =>
        ExecuteTransactionAsync<T>(session, (account, db, now, token) =>
            operation(account, new StoryRunStore(db, session), now, token), cancellationToken);

    public Task<T?> ExecuteGrowthAsync<T>(AccountSession session,
        Func<Account, IHeroGrowthReceiptStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class =>
        ExecuteTransactionAsync<T>(session, (account, db, now, token) =>
            operation(account, new HeroGrowthReceiptStore(db, account.Id, account.Generation), now, token), cancellationToken);

    public Task<T?> ExecuteZombieAsync<T>(AccountSession session,
        Func<Account, IStoryRunStore, IHeroGrowthReceiptStore, IZombieStandings, long, CancellationToken, Task<T?>> run,
        CancellationToken cancellationToken) where T : class =>
        ExecuteTransactionAsync<T>(session, (account, db, now, token) => run(account, new StoryRunStore(db, session),
            new HeroGrowthReceiptStore(db, account.Id, account.Generation), new ZombieStandings(db, session), now, token), cancellationToken);

    public Task<T?> ExecuteCinematicAsync<T>(AccountSession session,
        Func<Account, IStoryRunStore, ICinematicStandings, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class =>
        ExecuteTransactionAsync<T>(session, (account, db, now, token) => operation(account, new StoryRunStore(db, session),
            new CinematicStandings(db, account.Id), now, token), cancellationToken);

    private sealed class CinematicStandings(GameDbContext db, long accountId) : ICinematicStandings
    {
        public Task<CinematicStandingSource[]> ReadOthersAsync(CancellationToken cancellationToken) => db.Progress.AsNoTracking()
            .Where(row => row.Name == CinematicBattleService.ScoreField && row.AccountId != accountId)
            .Select(row => new CinematicStandingSource(row.AccountId, row.ValueJson, db.Progress
                .Where(profile => profile.AccountId == row.AccountId && profile.Name == "accountInfo")
                .Select(profile => profile.ValueJson).FirstOrDefault(),
                db.Progress.Where(profile => profile.AccountId == row.AccountId && profile.Name == PlayerProfile.NicknameFragment)
                    .Select(profile => profile.ValueJson).FirstOrDefault())).ToArrayAsync(cancellationToken);
    }

    private sealed class ZombieStandings(GameDbContext db, AccountSession session) : IZombieStandings
    {
        public Task<ZombieStanding[]> ReadSeasonAsync(long season, CancellationToken token) =>
            db.ZombieStandings.Where(row => row.Season == season).ToArrayAsync(token);

        public Task<ZombieStanding[]> ReadAccountAsync(CancellationToken token) =>
            ReadAccountAsync(session.AccountId, session.Generation, token);

        public Task<ZombieStanding[]> ReadAccountAsync(long accountId, int generation, CancellationToken token) =>
            db.ZombieStandings.Where(row => row.AccountId == accountId && row.Generation == generation).ToArrayAsync(token);

        public async Task<IReadOnlyDictionary<long, ZombieRankProfile>> ReadProfilesAsync(long[] accountIds, CancellationToken token)
        {
            var profiles = await db.Accounts.AsNoTracking().Where(account => accountIds.Contains(account.Id))
                .Select(account => new
                {
                    account.Id,
                    Profile = account.Progress.Where(row => row.Name == "accountInfo").Select(row => row.ValueJson).FirstOrDefault(),
                    Nickname = account.Progress.Where(row => row.Name == PlayerProfile.NicknameFragment)
                        .Select(row => row.ValueJson).FirstOrDefault(),
                }).ToArrayAsync(token);
            return profiles.ToDictionary(entry => entry.Id, entry =>
            {
                var profile = entry.Profile is null ? null : JsonNode.Parse(entry.Profile);
                return new ZombieRankProfile((long?)profile?["repHeroId"] ?? 0, (int?)profile?["repIconId"] ?? 0,
                    PlayerProfile.Nickname(entry.Id, entry.Nickname));
            });
        }

        public void Add(ZombieStanding standing) => db.ZombieStandings.Add(standing);
    }

    public async Task<Account?> LoadSelectedShopAccountAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Accounts.AsNoTracking().AsSplitQuery().Include(x => x.Balances).Include(x => x.Progress)
            .SingleOrDefaultAsync(x => db.ServerStates.Any(s => s.SelectedAccountId == x.Id), cancellationToken);
    }

    public Task<T?> ExecuteSelectedManagementAsync<T>(long accountId, int generation, string operation,
        Func<Account, IHeroGrowthReceiptStore, long, CancellationToken, Task<GameMasterMutation<T>?>> mutation,
        CancellationToken cancellationToken) where T : class =>
        ExecuteTransactionAsync<T>(accountId, generation,
            (db, token) => db.ServerStates.AnyAsync(x => x.SelectedAccountId == accountId, token),
            async (account, db, now, token) =>
            {
                var result = await mutation(account, new HeroGrowthReceiptStore(db, account.Id, account.Generation), now, token);
                if (!string.IsNullOrEmpty(result?.AuditDetails))
                    AddEvent(db, accountId, operation, result.AuditDetails);
                return result?.Value;
            }, cancellationToken);

    public async Task<GameMasterAccountState?> ReadGameMasterStateAsync(long accountId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var account = await db.Accounts.AsNoTracking().AsSplitQuery().Include(x => x.Balances)
            .Include(x => x.Items).SingleOrDefaultAsync(x => x.Id == accountId, cancellationToken);
        if (account is not null)
        {
            account.Progress = await db.Progress.AsNoTracking()
                .Where(p => p.AccountId == accountId && (p.Name == "energyRecovery" || p.Name == BurningRecovery.State)).ToListAsync(cancellationToken);
            SettleResources(account, clock.GetUtcNow().ToUnixTimeSeconds());
        }
        await transaction.CommitAsync(cancellationToken);
        return account is null ? null : new GameMasterAccountState(account.Id, account.Label, account.Generation,
            account.Balances.ToDictionary(x => x.Resource, x => x.Amount, StringComparer.Ordinal),
            account.Items.OrderBy(x => x.InstanceId).Select(x => new GameMasterItemStack(
                x.InstanceId, x.ItemId, x.ItemType, x.Quantity, x.DetailsJson)).ToArray());
    }

    public async Task<T> ExecuteManagementAsync<T>(long accountId, string operation,
        Func<Account, long, GameMasterMutation<T>> mutation, CancellationToken cancellationToken = default)
    {
        await mutationGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var account = await db.Accounts.AsSplitQuery().Include(x => x.Balances).Include(x => x.Characters)
                .Include(x => x.Items).Include(x => x.Progress)
                .SingleOrDefaultAsync(x => x.Id == accountId, cancellationToken)
                ?? throw new KeyNotFoundException("账号不存在。");
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            SettleResources(account, now);
            var result = mutation(account, now);
            SettleResources(account, now);
            account.UpdatedAt = now;
            AddEvent(db, accountId, operation, result.AuditDetails);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result.Value;
        }
        finally { mutationGate.Release(); }
    }

    private Task<T?> ExecuteTransactionAsync<T>(AccountSession session,
        Func<Account, GameDbContext, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class =>
        ExecuteTransactionAsync(session.AccountId, session.Generation,
            (db, token) => db.Sessions.AnyAsync(x => x.Token == session.Token
                && x.AccountId == session.AccountId && x.Generation == session.Generation && x.PacketKey != "", token),
            operation, cancellationToken);

    private async Task<T?> ExecuteTransactionAsync<T>(long accountId, int generation,
        Func<GameDbContext, CancellationToken, Task<bool>> authorize,
        Func<Account, GameDbContext, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class
    {
        // Use the same gate as reset/backup. Validation, state changes and receipts
        // commit together; a reset can never be followed by a stale gameplay write.
        await mutationGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (!await authorize(db, cancellationToken)) return null;
            var account = await db.Accounts.AsSplitQuery().Include(x => x.Balances)
                .Include(x => x.Characters).Include(x => x.Items).Include(x => x.Progress)
                .SingleOrDefaultAsync(x => x.Id == accountId && x.Generation == generation,
                    cancellationToken);
            if (account is null) return null;
            var defaults = MissingProgressDefaults(account, LegacyGameplayFields).Select(x =>
            {
                if (x.Name == "stagePlayInfo") x.ValueJson = StoryClearProgress.EmptyClearHistory;
                return (Fragment: x, OriginalJson: x.ValueJson);
            }).ToArray();
            account.Progress.AddRange(defaults.Select(x => x.Fragment));
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            SettleResources(account, now);
            var thresholdsBefore = popularity?.CaptureHeroThresholds(account);
            var result = await operation(account, db, now, cancellationToken);
            if (result is null) return null;
            if (thresholdsBefore is not null) popularity!.RecordHeroThresholds(account, thresholdsBefore, now);
            if (guidedTasks is not null) GrowthMissionService.RecordEvents(account, guidedTasks);
            if (achievements is not null) Achievements.ApplyEvents(account, achievements);
            if (timedActivities is not null) TimedActivities.ApplyEvents(account, timedActivities, now);
            if (passContent is not null) WeeklyPassService.Apply(account, passContent, now);
            if (dailyAchievements is not null) DailyAchievements.Apply(account, dailyAchievements, now);
            epicActivities?.Apply(account);
            foreach (var (fragment, original) in defaults)
            {
                // A read-only fallback is not worth writing just because an
                // unrelated transaction succeeded, even after reserialization.
                if (string.Equals(fragment.ValueJson, original, StringComparison.Ordinal)
                    || JsonNode.DeepEquals(JsonNode.Parse(fragment.ValueJson), JsonNode.Parse(original)))
                    account.Progress.Remove(fragment);
            }
            account.UpdatedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        finally
        {
            mutationGate.Release();
        }
    }

    private IEnumerable<AccountProgress> MissingProgressDefaults(Account account, HashSet<string> allowed)
    {
        var saved = account.Progress.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        return StarterProgress.Create(template, account.CreatedAt)
            .Where(x => allowed.Contains(x.Name) && !saved.Contains(x.Name));
    }

    private void ApplyTemplate(Account account, long initializedAt)
    {
        account.Balances = template.Balances.Select(x => new AccountBalance
        {
            Resource = x.Resource, Amount = x.Amount
        }).ToList();
        account.Characters = template.Characters.Select(x => new AccountCharacter
        {
            CharacterId = x.CharacterId, Level = x.Level, Experience = x.Experience,
            DetailsJson = x.DetailsJson
        }).ToList();
        account.Items = template.Items.Select(x => new AccountItem
        {
            InstanceId = x.InstanceId, ItemId = x.ItemId, ItemType = x.ItemType,
            Quantity = x.Quantity, DetailsJson = x.DetailsJson
        }).ToList();
        account.Progress = StarterProgress.Create(template, initializedAt);
    }

    private async Task<string> BackupAsync(GameDbContext db, long accountId, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(backupDirectory);
        var name = $"before-reset-{accountId}-{clock.GetUtcNow():yyyyMMddTHHmmss}-{Guid.NewGuid():N}.db";
        var path = Path.Combine(backupDirectory, name);
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await SqliteBackup.PublishAsync((SqliteConnection)db.Database.GetDbConnection(), path, cancellationToken);
        }
        finally { await db.Database.CloseConnectionAsync(); }
        return path;
    }

    private static async Task<Account> FindAsync(GameDbContext db, long accountId, CancellationToken cancellationToken)
    {
        return await db.Accounts.SingleOrDefaultAsync(
            x => x.Id == accountId, cancellationToken) ?? throw new KeyNotFoundException("账号不存在。");
    }

    private void AddEvent(GameDbContext db, long accountId, string operation, string details)
    {
        db.AdministrationEvents.Add(new AdministrationEvent
        {
            AccountId = accountId, Operation = operation, Details = details,
            CreatedAt = clock.GetUtcNow().ToUnixTimeSeconds()
        });
    }

    private static string NormalizeLabel(string label)
    {
        var normalized = label?.Trim();
        if (string.IsNullOrEmpty(normalized) || normalized.Any(char.IsControl))
        {
            throw new ArgumentException("请输入有效的账号备注。");
        }
        return normalized;
    }

    public void Dispose() => mutationGate.Dispose();
}
