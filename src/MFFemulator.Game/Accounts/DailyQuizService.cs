using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record QuizEntry(int Order, int Id, int Answer, int State, int[] Options);
public sealed record QuizResult(QuizEntry[] Questions, WarReward[] Rewards, long[] ChangedItems);

public sealed class DailyQuizService(IAccountReceiptStore accounts, SessionActivityContent content, RewardInventory inventory,
    ShieldProgression shield, FuturePassService futurePass)
{
    internal const int QuestionsPerDay = 5;
    private const int FuturePassRule = 2;
    private const string Field = "dailyQuiz";
    private readonly int[] questionIds = content.Quiz.Keys.Order().ToArray();

    public QuizEntry[] Questions(Account account, long now) => Current(Read(account), ShopService.ResetDay(now));

    public Task<JsonObject?> StartAsync(AccountSession session, Func<Account, QuizResult, long, JsonObject> project,
        CancellationToken token) => accounts.ExecuteGrowthAsync<JsonObject>(session, (account, _, now, _) =>
        {
            var saved = Read(account);
            var day = ShopService.ResetDay(now);
            var questions = Current(saved, day);
            if (questions.Length == 0)
            {
                if (!StoryClearProgress.HasCleared(StoryClearProgress.Project(account), content.QuizUnlockStage))
                    return Task.FromResult<JsonObject?>(null);
                var ids = (int[])questionIds.Clone();
                Random.Shared.Shuffle(ids);
                questions = ids.Take(QuestionsPerDay).Select((id, index) =>
                {
                    var options = Enumerable.Range(1, content.Quiz[id].Options).ToArray();
                    Random.Shared.Shuffle(options);
                    return new QuizEntry(index + 1, id, 0, 0, options);
                }).ToArray();
                Save(account, saved, day, questions);
            }
            return Task.FromResult<JsonObject?>(project(account, new(questions, [], []), now));
        }, token);

    public Task<JsonObject?> AnswerAsync(AccountSession session, int question, int answer, string? fingerprint,
        Func<Account, QuizResult, long, JsonObject> project, CancellationToken token) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancel) =>
        {
            var saved = Read(account);
            var day = ShopService.ResetDay(now);
            var questions = Current(saved, day);
            var key = fingerprint is null ? null : $"dailyQuiz:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancel) is { } previous)
            {
                var receipt = JsonSerializer.Deserialize<AnswerReceipt>(previous.ValueJson)!;
                return project(account, receipt.DayEnd == day ? new(questions, receipt.Rewards, receipt.ChangedItems) :
                    new(questions, [], []), now);
            }
            var index = Array.FindIndex(questions, row => row.Id == question);
            if (index < 0 || !questions[index].Options.Contains(answer) || !content.Quiz.TryGetValue(question, out var rule))
                return null;
            if (questions[index].State != 0) return project(account, new(questions, [], []), now);

            var correct = rule.Answer == answer;
            var reward = correct ? rule.Correct : rule.Incorrect;
            if (!inventory.CanGrantFixed(reward.Type, reward.Value)) return null;
            questions[index] = questions[index] with { Answer = answer, State = correct ? 2 : 1 };
            var changed = inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity)
                .Select(item => item.InstanceId).ToArray();
            shield.Award(account, rule.ShieldExperience);
            futurePass.RecordActivity(account, FuturePassRule, now);
            var entry = saved["questions"]!.AsArray()[index]!.AsObject();
            entry[nameof(QuizEntry.Answer)] = answer;
            entry[nameof(QuizEntry.State)] = questions[index].State;
            AccountProgressFragments.Save(account, Field, saved);
            if (key is not null) receipts.Add(new HeroGrowthReceipt
            {
                RequestKey = key, ValueJson = JsonSerializer.Serialize(new AnswerReceipt(day, [reward], changed)),
            });
            return project(account, new(questions, [reward], changed), now);
        }, token);

    private static JsonObject Read(Account account) =>
        AccountProgressFragments.Read(account, Field)?.AsObject() ?? new JsonObject();

    private static QuizEntry[] Current(JsonObject state, long day) =>
        (long?)state["dayEnd"] == day ? state["questions"]?.Deserialize<QuizEntry[]>() ?? [] : [];

    private static void Save(Account account, JsonObject state, long day, QuizEntry[] questions)
    {
        state["dayEnd"] = day;
        state["questions"] = JsonSerializer.SerializeToNode(questions);
        AccountProgressFragments.Save(account, Field, state);
    }

    private sealed record AnswerReceipt(long DayEnd, WarReward[] Rewards, long[] ChangedItems);
}
