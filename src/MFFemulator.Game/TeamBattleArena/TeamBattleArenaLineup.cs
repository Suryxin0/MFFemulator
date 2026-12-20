using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.TeamBattleArena;

public sealed record TeamBattleArenaLineup(int[][] Teams, int[] Presets, int? HiddenTeam);
public sealed record TeamBattleArenaLineupChange(int[][]? Teams, int[]? Presets, int? HiddenTeam);

public sealed class TeamBattleArenaLineups(IGameAccountStore accounts, IAccountReceiptStore transactions)
{
    public const string Field = "teamBattleArena";
    public const int TeamCount = 5;
    public const int HeroesPerTeam = 3;

    public Task<JsonObject?> ReadAsync(AccountSession session,
        Func<TeamBattleArenaLineup, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAsync<JsonObject>(session, (account, now) => respond(Project(account), now), token);

    public TeamBattleArenaLineup Project(Account account) => Project(Read(account));

    public Task<JsonObject?> SaveAsync(AccountSession session, TeamBattleArenaLineupChange change,
        string? fingerprint, Func<TeamBattleArenaLineup, long, JsonObject> respond, CancellationToken token) =>
        transactions.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancel) =>
        {
            var key = fingerprint is null ? null : $"teamBattleArena:lineup:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancel) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();

            var state = Read(account);
            if (change.Teams is { } teams)
            {
                var owned = account.Characters.Select(hero => (int?)JsonNode.Parse(hero.DetailsJson)?["gid"]).ToHashSet();
                if (teams.SelectMany(team => team).Any(group => group > 0 && !owned.Contains(group))) return null;
                state["teams"] = JsonSerializer.SerializeToNode(teams);
            }
            if (change.Presets is { } presets) state["presets"] = JsonSerializer.SerializeToNode(presets);
            if (change.HiddenTeam is { } hidden) state["hiddenTeam"] = hidden;

            AccountProgressFragments.Save(account, Field, state);
            var response = respond(Project(state), now);
            if (key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    private static JsonObject Read(Account account) =>
        AccountProgressFragments.Read(account, Field)?.AsObject() ?? new();

    private static TeamBattleArenaLineup Project(JsonObject state) =>
        new(state["teams"]?.Deserialize<int[][]>() ?? [],
            state["presets"]?.Deserialize<int[]>() ?? [], (int?)state["hiddenTeam"]);
}
