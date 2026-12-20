using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.WorldBoss;

public sealed partial class WorldBossService
{
    public Task<JsonObject?> RerollAsync(AccountSession session, int type, int[] targets, string? request,
        Func<Account, RaidDailyChange, long, JsonObject> respond, CancellationToken token) =>
        receipts.ExecuteGrowthAsync(session, async (account, book, now, cancellation) =>
        {
            var identity = request is null ? null : "world-boss-daily:" + request;
            if (identity is not null && await book.FindAsync(identity, cancellation) is { } existing)
                return JsonNode.Parse(existing.ValueJson)!.AsObject();
            var progress = Read(account);
            var day = Today(progress, now);
            var daily = DailyBosses(StageStates(account, progress), day, now);
            var selection = daily.FirstOrDefault(row => row.Type == type && row.Group > 0);
            // The native third tab displays Legendary as a fallback until Mythic has a daily boss.
            if (selection is null && type == 3)
                selection = daily.First(row => row.Type == 2);
            if (selection is null) return null;

            var current = selection.Group;
            var count = (int?)day["rerolls"] ?? 0;
            var availableTargets = targets.Intersect(selection.Candidates).ToHashSet();
            var attempts = targets.Length == 0 ? 1 : availableTargets.Count == 0 ? 0 : content.Daily.MaximumAttempts;
            var history = new List<int>(attempts);
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                var choices = selection.Candidates.Where(group => group != current).ToArray();
                if (choices.Length == 0) break;
                var price = checked(content.Daily.InitialCost + content.Daily.CostIncrement * (long)count);
                if (account.Balances.Single(balance => balance.Resource == "gcoin").Amount < price) break;
                CurrencyChanges.Spend(account, "gcoin", price);
                current = choices[RandomNumberGenerator.GetInt32(choices.Length)];
                history.Add(current);
                count++;
                if (availableTargets.Contains(current)) break;
            }
            if (history.Count > 0)
            {
                RememberToday(day, daily);
                Object(day, "dailyGroups")[Key(selection.Type)] = current;
                day["rerolls"] = count;
                if (day.Parent is null) progress["day"] = day;
                AccountProgressFragments.Save(account, Progress, progress);
            }
            var response = respond(account, new(type, current, count, history), now);
            if (identity is not null) book.Add(new HeroGrowthReceipt { RequestKey = identity, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    public Task<JsonObject?> ClaimBonusAsync(AccountSession session, string? request,
        Func<Account, RaidBonusClaim, long, JsonObject> respond, CancellationToken token) =>
        receipts.ExecuteGrowthAsync(session, async (account, book, now, cancellation) =>
        {
            var identity = request is null ? null : "world-boss-bonus:" + request;
            if (identity is not null && await book.FindAsync(identity, cancellation) is { } existing)
                return JsonNode.Parse(existing.ValueJson)!.AsObject();
            var progress = Read(account);
            var count = (int?)progress["bonusCount"] ?? 0;
            WarReward? reward = null;
            if (count >= content.BonusLimit)
            {
                mailbox.QueueItemSelector(account, 1, now, int.MaxValue, content.BonusSelector);
                reward = new(307, content.BonusSelector, 1);
                progress["bonusCount"] = count = 0;
                AccountProgressFragments.Save(account, Progress, progress);
            }
            var response = respond(account, new(count, reward), now);
            if (identity is not null) book.Add(new HeroGrowthReceipt { RequestKey = identity, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    private IReadOnlyList<RaidDailyBoss> DailyBosses(IReadOnlyList<RaidStageState> stages, JsonObject day, long now)
    {
        var candidates = stages.Where(stage => stage.Active).Select(row => row.Stage).ToLookup(content.DailyType, stage => stage.Group);
        var rotation = ShopService.ResetDay(now) / 86_400;
        return Enumerable.Range(1, 3).Select(type =>
        {
            var groups = candidates[type].Distinct().Order().ToArray();
            var selected = (int?)day["dailyGroups"]?[Key(type)] ?? 0;
            if (groups.Length > 0 && !groups.Contains(selected))
                selected = groups[(int)((rotation % groups.Length + groups.Length) % groups.Length)];
            return new RaidDailyBoss(type, selected, groups);
        }).ToArray();
    }

    private static void RememberToday(JsonObject day, IReadOnlyList<RaidDailyBoss> daily)
    {
        foreach (var boss in daily.Where(row => row.Group > 0))
            Object(day, "dailyGroups")[Key(boss.Type)] = boss.Group;
    }
}
