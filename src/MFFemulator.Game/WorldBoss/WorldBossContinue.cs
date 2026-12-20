using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.WorldBoss;

public sealed partial class WorldBossService
{
    // Fixed-price local rule confirmed during Phase 39.
    public const int ContinuePrice = 600;
    private const int ContinuesPerBattle = 5;
    private const string ActiveContinues = "activeContinues";

    private int StartContinue(Account account, JsonObject progress, WorldBossStage stage, string gameKey, bool challenge, long now)
    {
        var supported = content.DailyType(stage) != 0 && IsRewarded(Today(progress, now), challenge);
        if (supported)
        {
            Object(progress, ActiveContinues)[Key(stage.RaidId)] = new JsonObject
            {
                ["gameKey"] = gameKey,
                ["remaining"] = ContinuesPerBattle,
            };
            AccountProgressFragments.Save(account, Progress, progress);
            return ContinuesPerBattle;
        }
        if (progress[ActiveContinues] is JsonObject active && active.Remove(Key(stage.RaidId)))
            AccountProgressFragments.Save(account, Progress, progress);
        return 0;
    }

    private static bool EndContinue(JsonObject progress, int raid, string gameKey)
    {
        var key = Key(raid);
        return progress[ActiveContinues] is JsonObject active && (string?)active[key]?["gameKey"] == gameKey && active.Remove(key);
    }

    public Task<JsonObject?> ContinueAsync(AccountSession session, int raid, string? request,
        Func<Account, int, long, JsonObject> respond, CancellationToken token) =>
        receipts.ExecuteGrowthAsync(session, async (account, book, now, cancellation) =>
        {
            var identity = request is null ? null : "world-boss-continue:" + request;
            if (identity is not null && await book.FindAsync(identity, cancellation) is { } existing)
                return JsonNode.Parse(existing.ValueJson)!.AsObject();

            var progress = Read(account);
            var active = progress[ActiveContinues]?[Key(raid)];
            if ((int?)active?["remaining"] is not > 0 || !CurrencyChanges.TrySpendCrystals(account, ContinuePrice)) return null;
            var remaining = (int)active!["remaining"]! - 1;
            active["remaining"] = remaining;
            AccountProgressFragments.Save(account, Progress, progress);

            var response = respond(account, remaining, now);
            if (identity is not null) book.Add(new HeroGrowthReceipt { RequestKey = identity, ValueJson = response.ToJsonString() });
            return response;
        }, token);
}
