using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Persistence;

public sealed record StoryRunMigrationResult(int Accounts, int Runs, int Starts, string? BackupPath);

// Run during startup before accepting requests. Schema migration is additive;
// this separate, backed-up transaction copies then removes legacy hot JSON.
public static class StoryRunMigration
{
    public static async Task<StoryRunMigrationResult> MigrateLegacyAsync(GameDbContext db,
        string backupDirectory, CancellationToken cancellationToken = default)
    {
        var stories = await db.Progress.Where(x => x.Name == "story").ToListAsync(cancellationToken);
        var legacy = stories.Select(x => (Fragment: x, State: JsonNode.Parse(x.ValueJson)!.AsObject()))
            .Where(x => x.State.ContainsKey("runs") || x.State.ContainsKey("starts")).ToArray();
        if (legacy.Length == 0) return new(0, 0, 0, null);

        // Use the same SQLite online-backup mechanism as account reset. Keep it
        // outside the write transaction, and never continue if backup fails.
        Directory.CreateDirectory(backupDirectory);
        var backupPath = Path.Combine(backupDirectory, $"before-story-runs-{DateTimeOffset.UtcNow:yyyyMMddTHHmmss}-{Guid.NewGuid():N}.db");
        await db.Database.OpenConnectionAsync(cancellationToken);
        await using (var backup = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = backupPath, Pooling = false
        }.ToString()))
        {
            await backup.OpenAsync(cancellationToken);
            ((SqliteConnection)db.Database.GetDbConnection()).BackupDatabase(backup);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var repairs = new List<(Account Account, JsonObject Progress, AccountProgress? Provisional)>();
        var runCount = 0;
        var startCount = 0;
        foreach (var (fragment, state) in legacy)
        {
            var account = await db.Accounts.Include(x => x.Progress)
                .SingleAsync(x => x.Id == fragment.AccountId, cancellationToken);
            AccountProgress? provisional = null;
            if (account.Progress.All(x => x.Name != "stagePlayInfo"))
            {
                provisional = new AccountProgress { AccountId = account.Id, Name = "stagePlayInfo",
                    ValueJson = StoryClearProgress.EmptyClearHistory };
                account.Progress.Add(provisional);
            }
            var projected = StoryClearProgress.Project(account, state);
            if (provisional is not null) account.Progress.Remove(provisional);
            repairs.Add((account, projected, provisional));
            var runs = state["runs"]?.AsObject() ?? new JsonObject();
            foreach (var (gameKey, value) in runs)
            {
                if (value is not JsonObject run) throw new InvalidDataException("Legacy story run is not an object.");
                var stageId = run["stageID"]!.GetValue<int>();
                var existing = await db.StoryRuns.FindAsync([account.Id, account.Generation, gameKey], cancellationToken);
                if (existing is null)
                    db.StoryRuns.Add(new StoryRun { AccountId = account.Id, Generation = account.Generation,
                        GameKey = gameKey, StageId = stageId, ValueJson = run.ToJsonString() });
                else if (existing.StageId != stageId || !JsonNode.DeepEquals(JsonNode.Parse(existing.ValueJson), run))
                    throw new InvalidDataException("Story migration found conflicting run data; backup retained.");
                runCount++;
            }
            foreach (var (requestKey, value) in state["starts"]?.AsObject() ?? new JsonObject())
            {
                var gameKey = value!.GetValue<string>();
                // Legacy signatures must resolve without inventing a new run.
                if (!runs.ContainsKey(gameKey))
                    throw new InvalidDataException("Story migration found an unresolved start receipt; backup retained.");
                var existing = await db.StoryStarts.FindAsync([account.Id, account.Generation, requestKey], cancellationToken);
                if (existing is null)
                    db.StoryStarts.Add(new StoryStartReceipt { AccountId = account.Id,
                        Generation = account.Generation, RequestKey = requestKey, GameKey = gameKey });
                else if (existing.GameKey != gameKey)
                    throw new InvalidDataException("Story migration found conflicting start data; backup retained.");
                startCount++;
            }
        }
        // Both saves are in the same transaction. An interruption between copy
        // and source removal cannot leave half-migrated progress committed.
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (fragment, state) in legacy)
        {
            state.Remove("runs");
            state.Remove("starts");
            fragment.ValueJson = state.ToJsonString();
        }
        foreach (var (account, progress, provisional) in repairs)
        {
            if (provisional is not null)
            {
                if (progress["stageClearInfo"] is not JsonArray { Count: > 0 }) continue;
                account.Progress.Add(provisional);
            }
            StoryClearProgress.Save(account, progress);
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(legacy.Length, runCount, startCount, backupPath);
    }
}
