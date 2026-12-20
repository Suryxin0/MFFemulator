using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.WorldBoss;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

public sealed record WorldBossStanding(long AccountId, string Nickname, int Score, string Heroes);

public sealed class WorldBossRankStore(IDbContextFactory<GameDbContext> contexts, WorldBossContent content,
    HigherGrowthContent heroes)
{
    private readonly HashSet<int> heroGroups = heroes.Heroes.Values.Select(hero => hero.Group).ToHashSet();

    public async Task<IReadOnlyList<WorldBossStanding>?> ReadAsync(AccountSession session, int group,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await IsAuthorizedAsync(db, session, cancellationToken)) return null;

        // Account reset replaces Progress in the same transaction that advances Generation.
        var records = await db.Progress.AsNoTracking().Where(row => row.Name == WorldBossService.Progress)
            .Select(row => new
            {
                row.AccountId,
                Score = row.ValueJson,
                Nickname = db.Progress.Where(profile => profile.AccountId == row.AccountId && profile.Name == PlayerProfile.NicknameFragment)
                    .Select(profile => profile.ValueJson).FirstOrDefault(),
            }).ToArrayAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var standings = new List<WorldBossStanding>();
        var key = group.ToString(CultureInfo.InvariantCulture);
        foreach (var row in records)
        {
            var best = JsonNode.Parse(row.Score)?["masters"]?[key];
            if ((int?)best?["best"] is not > 0) continue;
            var nickname = PlayerProfile.EncodedNickname(row.AccountId, row.Nickname);
            var heroes = best!["bestHeroes"] is JsonArray team ? string.Join(',', team.Select(value => (long?)value ?? 0)) : "";
            standings.Add(new(row.AccountId, nickname, (int)best["best"]!, heroes));
        }
        return standings.OrderByDescending(row => row.Score).ThenBy(row => row.AccountId).ToArray();
    }

    public async Task<RaidPopularityRow[]?> ReadPopularityAsync(AccountSession session, int group, int difficulty,
        bool assist, CancellationToken token)
    {
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await IsAuthorizedAsync(db, session, token)) return null;

        var stages = content.Stages.Values.Where(stage => stage.Group == group && stage.Type == difficulty).ToArray();
        var stageIds = stages.Select(stage => stage.StageId).Distinct().ToArray();
        if (stageIds.Length == 0) return [];

        var raidIds = stages.Select(stage => stage.RaidId).ToHashSet();
        var runs = await db.StoryRuns.AsNoTracking().Where(run => stageIds.Contains(run.StageId) &&
                db.Accounts.Any(account => account.Id == run.AccountId && account.Generation == run.Generation))
            .Select(run => run.ValueJson).ToArrayAsync(token);
        await transaction.CommitAsync(token);

        return WorldBossPopularity.Rank(runs.SelectMany(value => ReadParticipants(value, raidIds, assist)));
    }

    private int[] ReadParticipants(string json, HashSet<int> stages, bool assist)
    {
        if (JsonNode.Parse(json) is not JsonObject saved ||
            (int?)saved[WorldBossService.RunField] is not { } raid || !stages.Contains(raid) || saved["finish"] is null)
            return [];

        if (assist)
            return (saved["helpers"]?.Deserialize<int[]>() ?? []).Where(heroGroups.Contains).Distinct().ToArray();
        return (saved["team"]?.Deserialize<long[]>() ?? []).Select(id => heroes.Heroes.GetValueOrDefault(id)?.Group ?? 0)
            .Where(group => group > 0).Distinct().ToArray();
    }

    private static Task<bool> IsAuthorizedAsync(GameDbContext db, AccountSession session, CancellationToken token) =>
        db.Accounts.AnyAsync(account => account.Id == session.AccountId && account.Generation == session.Generation
            && db.Sessions.Any(row => row.AccountId == account.Id && row.Generation == account.Generation
                && row.Token == session.Token && row.PacketKey != ""), token);
}
