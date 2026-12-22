using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class SessionActivityRequests(AttendanceService attendance, DailyQuizService quiz, AccountResponses accountResponses)
{
    public Task<JsonObject?> AttendanceAsync(AccountSession session, CancellationToken token) =>
        attendance.RefreshAsync(session, (account, progress, now) =>
        {
            var response = accountResponses.Project("AttendanceInfo", account, now);
            var desc = response["desc"]!.AsObject();
            WriteMonthly(desc, progress);
            desc["unreadMailCount"] = MailboxService.Count(account, now);
            return response;
        }, token);

    public JsonObject DirectInfo(Account account, long now)
    {
        var desc = AttendanceService.Direct(account) ?? new JsonObject
        {
            ["directAttendanceID"] = 0, ["directAttendanceCount"] = 0,
            ["directAttendanceReward"] = "", ["directAttendanceRewardTime"] = 0,
        };
        desc["ugi"] = CurrencyChanges.Project(account);
        return Reply(now, desc);
    }

    public Task<JsonObject?> DirectRewardAsync(AccountSession session, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        if (!Number(fields, "aID", out var group) || !Number(fields, "rCnt", out var count))
            return Task.FromResult<JsonObject?>(null);
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        return attendance.ClaimAsync(session, group, count, fingerprint, (account, result, now) =>
        {
            var response = DirectInfo(account, now);
            var desc = response["desc"]!.AsObject();
            desc["attachedItemList"] = RewardRows(result.Rewards);
            desc["updateItemList"] = Items(account, result.ChangedItems);
            desc["unreadMailCount"] = MailboxService.Count(account, now);
            desc["isSendMail"] = result.Mailed ? 2 : 0;
            return response;
        }, token);
    }

    public Task<JsonObject?> QuizAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        if (operation == "StartQuiz")
            return quiz.StartAsync(session, (account, result, now) => Reply(now, new JsonObject
            {
                ["mql"] = QuizRows(result.Questions), ["ugi"] = CurrencyChanges.Project(account),
            }), token);
        if (!Number(fields, "quizID", out var question) || !Number(fields, "answer", out var answer))
            return Task.FromResult<JsonObject?>(null);
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        return quiz.AnswerAsync(session, question, answer, fingerprint, QuizAnswer, token);
    }

    public void WriteProgress(string operation, JsonObject desc, Account account, long now)
    {
        if (operation is "Login" or "GetAchievementList") desc["mql"] = QuizRows(quiz.Questions(account, now));
        if (operation == "Login") WriteMonthly(desc, attendance.Monthly(account));
        if (operation is "SyncData" or "RenewData")
        {
            if (AttendanceService.Direct(account) is { } direct) desc["daInfo"] = direct;
            else desc.Remove("daInfo");
        }
    }

    private static void WriteMonthly(JsonObject desc, MonthlyAttendance monthly)
    {
        desc["attendanceRewardGroupID"] = monthly.Group;
        desc["attendanceCount"] = monthly.Count;
    }

    private static JsonArray Items(Account account, long[] serials) =>
        new(account.Items.Where(item => serials.Contains(item.InstanceId)).Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray());

    private static JsonArray QuizRows(QuizEntry[] rows) => new(rows.Select(row => (JsonNode)new JsonObject
    {
        ["mqi"] = row.Order, ["mqid"] = row.Id, ["mqan"] = row.Answer, ["mqst"] = row.State,
        ["mqaol"] = new JsonArray(row.Options.Select(option => (JsonNode)JsonValue.Create(option)!).ToArray()),
    }).ToArray());

    private static JsonObject QuizAnswer(Account account, QuizResult result, long now)
    {
        var profile = JsonNode.Parse(account.Progress.Single(row => row.Name == "accountInfo").ValueJson)!;
        var ugi = CurrencyChanges.Project(account);
        return Reply(now, new JsonObject
        {
            ["mql"] = QuizRows(result.Questions),
            ["shieldLevel"] = profile["sLv"]?.DeepClone(), ["shieldExp"] = profile["sExp"]?.DeepClone(),
            ["energy"] = ugi["ge"]?.DeepClone(), ["maxEnergy"] = ugi["gmaxE"]?.DeepClone(),
            ["energyChargeTime"] = ugi["geCTime"]?.DeepClone(), ["coin"] = ugi["gcoin"]?.DeepClone(), ["ugi"] = ugi,
            ["attachedItemList"] = RewardRows(result.Rewards), ["updateItemList"] = Items(account, result.ChangedItems),
        });
    }
}
