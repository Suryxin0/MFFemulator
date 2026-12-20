using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.WorldBoss;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

public sealed record WorldBossStanding(long AccountId, string Nickname, int Score, string Heroes);

public sealed class WorldBossRankStore(IDbContextFactory<GameDbContext> contexts)
{
    public async Task<IReadOnlyList<WorldBossStanding>?> ReadAsync(AccountSession session, int group,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var authorized = await db.Accounts.AnyAsync(account => account.Id == session.AccountId &&
            account.Generation == session.Generation && db.Sessions.Any(row => row.AccountId == account.Id &&
                row.Generation == account.Generation && row.Token == session.Token && row.PacketKey != ""), cancellationToken);
        if (!authorized) return null;

        // Account reset replaces Progress in the same transaction that advances Generation.
        var records = await db.Progress.AsNoTracking().Where(row => row.Name == WorldBossService.Progress)
            .Select(row => new
            {
                row.AccountId,
                Score = row.ValueJson,
                Profile = db.Progress.Where(profile => profile.AccountId == row.AccountId && profile.Name == "accountInfo")
                    .Select(profile => profile.ValueJson).FirstOrDefault(),
            }).ToArrayAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var standings = new List<WorldBossStanding>();
        var key = group.ToString(CultureInfo.InvariantCulture);
        foreach (var row in records)
        {
            var best = JsonNode.Parse(row.Score)?["masters"]?[key];
            if ((int?)best?["best"] is not > 0) continue;
            var nickname = row.Profile is null ? "" : (string?)JsonNode.Parse(row.Profile)?["nick"] ?? "";
            var heroes = best!["bestHeroes"] is JsonArray team ? string.Join(',', team.Select(value => (long?)value ?? 0)) : "";
            standings.Add(new(row.AccountId, nickname, (int)best["best"]!, heroes));
        }
        return standings.OrderByDescending(row => row.Score).ThenBy(row => row.AccountId).ToArray();
    }
}
