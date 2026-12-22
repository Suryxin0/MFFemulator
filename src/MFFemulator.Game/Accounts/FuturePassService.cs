using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record FuturePassClaim(JsonObject Info, IReadOnlyList<(int Id, ShopReward Reward)> Rewards,
    IReadOnlyList<AccountItem> Items, bool Mailed);

public sealed class FuturePassService(IAccountReceiptStore accounts, PassContent content,
    RewardInventory inventory, MailboxService mailbox)
{
    private const string Field = "localFuturePass";
    private sealed record Receipt(int Season, FuturePassReward[] Rewards, long[] Items, bool Mailed);

    public JsonObject Info(Account account, long now)
    {
        var season = VisibleSeason(now);
        var imported = AccountProgressFragments.Read(account, "futurePassInfo") as JsonObject;
        if (season is null || content.FutureAt(now) is null && (int?)imported?["futurePassSeason"] > season.Id)
            return imported ?? new JsonObject();
        var state = Read(account, season);
        var result = state.DeepClone().AsObject();
        var points = (int?)state["futurePassPoint"] ?? 0;
        var grades = ActiveGrades(account, season, state, now);
        result["futurePassSeason"] = season.Id;
        result["futurePassPoint"] = points;
        result["futurePassStep"] = Step(points);
        result["startTime"] = season.Starts;
        result["endTime"] = season.Ends;
        if (!result.ContainsKey("dailyReward")) result["dailyReward"] = 0;
        result["rewardInfo"] = new JsonArray(grades.Values.Select(row => row.DeepClone()).ToArray());
        return result;
    }

    public JsonObject Details(Account account, long now)
    {
        var details = Info(account, now);
        if (VisibleSeason(now) is not { } season) return details;
        details["rewardAllOpenYn"] = 1;
        details["operateInfo"] = new JsonObject
        {
            ["startTime"] = season.Starts, ["endTime"] = season.Ends,
            ["goodID1"] = season.LegendaryGoods, ["goodID2"] = season.MythicGoods,
        };
        details["termServiceList"] = WarPaidEntitlement.TermServices(account);
        return details;
    }

    public void AddPoints(Account account, int points, long now)
    {
        if (points <= 0 || content.FutureAt(now) is not { } season || !Unlocked(account)) return;
        var state = Read(account, season);
        var current = (int?)state["futurePassPoint"] ?? 0;
        if (current >= content.FutureSteps[^1].Points) return;
        state["futurePassPoint"] = (int)Math.Min(checked((long)current + points), content.FutureSteps[^1].Points);
        Save(account, season, state);
    }

    public int RecordActivity(Account account, int ruleId, long now, int quantity = 1)
    {
        var activity = content.FutureActivities.SingleOrDefault(row => row.Id == ruleId);
        return Record(account, activity, now, quantity);
    }

    public int RecordStage(Account account, int stageType, long now, int quantity = 1)
    {
        var activity = content.FutureActivities.SingleOrDefault(row => stageType > 0 && row.StageType == stageType);
        return Record(account, activity, now, quantity);
    }

    internal static JsonObject ReplaySettlement(JsonObject reply)
    {
        // A settlement receipt keeps its original awards. The client treats
        // this field as a relative advance, so a replay must not repeat it.
        var replay = reply.DeepClone().AsObject();
        (replay["desc"] as JsonObject)?.Remove("addFuturePassPoint");
        return replay;
    }

    private int Record(Account account, FuturePassActivity? activity, long now, int quantity)
    {
        if (activity is null || content.FutureAt(now) is not { } season || !Unlocked(account)) return 0;
        var state = Read(account, season);
        var before = (int?)state["futurePassPoint"] ?? 0;
        var grade = ActiveGrades(account, season, state, now).Keys.Max();
        AddPoints(account, checked(quantity * activity.Points[grade]), now);
        return ((int?)Read(account, season)["futurePassPoint"] ?? 0) - before;
    }

    public Task<JsonObject?> ExecuteAsync(AccountSession session, bool purchase, int? step, string? fingerprint,
        Func<Account, FuturePassClaim, long, JsonObject> respond,
        CancellationToken token) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancel) =>
        {
            var receiptId = fingerprint is null ? null : $"futurePass:{fingerprint}";
            if (receiptId is not null && await receipts.FindAsync(receiptId, cancel) is { } saved)
            {
                var receipt = JsonSerializer.Deserialize<Receipt>(saved.ValueJson)!;
                var info = Info(account, now);
                if ((int?)info["futurePassSeason"] != receipt.Season)
                    return respond(account, new(info, [], [], false), now);
                return respond(account, new(info, receipt.Rewards.Select(row => (row.Id, row.Reward)).ToArray(),
                    account.Items.Where(row => receipt.Items.Contains(row.InstanceId)).ToArray(), receipt.Mailed), now);
            }
            if (content.FutureAt(now) is not { } season || !Unlocked(account)) return null;
            var state = Read(account, season);
            var current = Step((int?)state["futurePassPoint"] ?? 0);
            var awards = new PassAwards(inventory, mailbox);
            var awarded = new List<FuturePassReward>();
            if (purchase)
            {
                if (step is not int target || current >= target || target > content.FutureSteps.Length) return null;
                var price = content.FutureSteps.Skip(current).Take(target - current).Sum(row => (long)row.Price);
                if (!CurrencyChanges.TrySpendCrystals(account, price)) return null;
                state["futurePassPoint"] = content.FutureSteps[target - 1].Points;
            }
            else
            {
                var grades = ActiveGrades(account, season, state, now);
                foreach (var row in content.FutureRewards.Where(row => row.Group == season.RewardGroup &&
                    (step is null || row.Step == step) && row.Step <= current && grades.ContainsKey(row.Grade))
                    .OrderBy(row => row.Step).ThenBy(row => row.Grade))
                {
                    var claimed = grades[row.Grade]["rewardList"]!.AsArray();
                    if ((int?)claimed[row.Step - 1] == 1 || !awards.Grant(account, [row.Reward], now)) continue;
                    claimed[row.Step - 1] = 1;
                    awarded.Add(row);
                }
                if (awarded.Count > 0)
                {
                    var historical = (state["rewardInfo"] as JsonArray)?.OfType<JsonObject>()
                        .Where(row => (int?)row["futurePassGrade"] is not int grade || !grades.ContainsKey(grade)) ?? [];
                    state["rewardInfo"] = new JsonArray(historical.Concat(grades.Values).Select(row => row.DeepClone()).ToArray());
                }
            }
            if (purchase || awarded.Count > 0) Save(account, season, state);
            var result = respond(account, new(Info(account, now), awarded.Select(row => (row.Id, row.Reward)).ToArray(),
                awards.Items.Values.ToArray(), awards.Mailed), now);
            if (receiptId is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = receiptId, ValueJson = JsonSerializer.Serialize(
                    new Receipt(season.Id, awarded.ToArray(), awards.Items.Keys.ToArray(), awards.Mailed)) });
            return result;
        }, token);

    private FuturePassSeason? VisibleSeason(long now) =>
        content.FutureAt(now) ?? content.Seasons.Where(row => row.Starts <= now).MaxBy(row => row.Starts);

    private bool Unlocked(Account account) => StoryClearProgress.HasCleared(StoryClearProgress.Project(account), content.FutureUnlockStage);

    private int Step(int points) => content.FutureSteps.LastOrDefault(row => row.Points <= points)?.Id ?? 1;

    private static string Key(FuturePassSeason season) => season.Id.ToString(CultureInfo.InvariantCulture);

    private static JsonObject Read(Account account, FuturePassSeason season)
    {
        if (AccountProgressFragments.Read(account, Field)?[Key(season)] is JsonObject local) return local;
        if (AccountProgressFragments.Read(account, "futurePassInfo") is JsonObject imported &&
            (int?)imported["futurePassSeason"] == season.Id &&
            (long?)imported["startTime"] == season.Starts && (long?)imported["endTime"] == season.Ends) return imported;
        return new JsonObject();
    }

    private static void Save(Account account, FuturePassSeason season, JsonObject state)
    {
        var seasons = AccountProgressFragments.Read(account, Field)?.AsObject() ?? new JsonObject();
        seasons[Key(season)] = state.DeepClone();
        AccountProgressFragments.Save(account, Field, seasons);
    }

    private Dictionary<int, JsonObject> ActiveGrades(Account account, FuturePassSeason season, JsonObject state, long now)
    {
        var grades = new Dictionary<int, JsonObject>();
        var stored = (state["rewardInfo"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        foreach (var (grade, goods) in new[] { (0, 0), (1, season.LegendaryGoods), (2, season.MythicGoods) })
        {
            var row = stored.FirstOrDefault(value => (int?)value["futurePassGrade"] == grade);
            if (grade != 0 && row is null && !OwnsGrade(account, season, goods, now)) continue;
            row = row?.DeepClone().AsObject() ?? new JsonObject { ["futurePassGrade"] = grade };
            var rewards = row["rewardList"] as JsonArray;
            if (rewards is null) row["rewardList"] = rewards = new JsonArray();
            while (rewards.Count < content.FutureSteps.Length) rewards.Add(0);
            grades.Add(grade, row);
        }
        return grades;
    }

    private bool OwnsGrade(Account account, FuturePassSeason season, int goods, long now) =>
        content.Goods.SingleOrDefault(value => value.Id == goods) is { } product &&
        WarPaidEntitlement.TermServices(account).OfType<JsonObject>().Any(row =>
            (int?)row["abilityID"] == product.Ability && ((long?)row["expireTime"] == season.Ends ||
                content.FutureAt(now)?.Id == season.Id && (long?)row["expireTime"] > now));
}
