using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task AllianceApplicationsPersistWhileResetMembersLeaveTheCurrentRoster()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        string leaderToken, leaderKey;
        long guild, secondId;
        try
        {
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (leaderToken, leaderKey) = await CreateAccountAsync(server, client);
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "alliance-test-gold",
                    (account, _) =>
                    {
                        account.Balances.Single(row => row.Resource == "gcoin").Amount = 1_000_000;
                        return new GameMasterMutation<bool>(true, "");
                    });
                var create = $"CreateAlliance?country=cn&guildName={AllianceText("测试联盟")}&cKey=create";
                var created = await Send(client, leaderToken, leaderKey, create);
                guild = (long)created["guID"]!;
                Assert.True(guild > 0);
                Assert.Equal(500_000, (int)created["ugi"]!["gcoin"]!);
                Assert.True(JsonNode.DeepEquals(created, await Send(client, leaderToken, leaderKey, create)));

                secondId = await admin.CreateAsync("Alliance applicant");
                await admin.SelectAsync(secondId);
                var other = await admin.OpenSelectedGameSessionAsync();
                var found = await Send(client, other.Binding.Token, other.PacketKey,
                    $"SearchAlliance?guildName={AllianceText("测试联盟")}");
                Assert.Equal(guild, (long)found["pgld"]!["guID"]!);
                var pending = await Send(client, other.Binding.Token, other.PacketKey, $"JoinAlliance?guID={guild}&cKey=apply");
                Assert.Equal(0, (long)pending["guID"]!);
                Assert.Equal(guild, (long)pending["lastReqJoinGuID"]!);

                var applicants = await Send(client, leaderToken, leaderKey, $"GetAllianceReqJoinList?guID={guild}");
                Assert.Equal(secondId, (long)Assert.Single(applicants["reqUserList"]!.AsArray())!["uID"]!);
                var accepted = await Send(client, leaderToken, leaderKey,
                    $"DecideAllianceReqJoin?guID={guild}&id=1&targetID={secondId}&decide=1&cKey=accept");
                Assert.Equal(2, (int)accepted["cMemCnt"]!);

                var login = await Send(client, other.Binding.Token, other.PacketKey, "Login?");
                Assert.Equal(guild, (long)login["accountInfo"]!["guID"]!);
                Assert.Equal(2, (int)login["cMemCnt"]!);

                var donate = $"ContributeAllianceShop?guID={guild}&cQty=50000&isn=0&qty=0&iID=0&ty=0&cKey=donate";
                var donated = await Send(client, leaderToken, leaderKey, donate);
                Assert.Equal(450_000, (int)donated["ugi"]!["gcoin"]!);
                Assert.Equal(10, (int)donated["addAlliPoint"]!);
                Assert.Equal(100, (int)donated["addShopExp"]!);
                Assert.True(JsonNode.DeepEquals(donated, await Send(client, leaderToken, leaderKey, donate)));

                clock.Now = clock.Now.AddDays(1);
                var attend = $"AttendAlliance?guID={guild}&cKey=attend";
                var firstAttendance = await Send(client, leaderToken, leaderKey, attend);
                Assert.Equal(1, (int)firstAttendance["tdayAttendCnt"]!);
                Assert.Equal(250, (int)firstAttendance["addExp"]!);
                Assert.Equal(450_000, (int)firstAttendance["ugi"]!["gcoin"]!);
                Assert.Equal(3, (int)firstAttendance["unreadMailCount"]!);
                Assert.Contains(firstAttendance["rewardList"]!.AsArray(), row => (int?)row?["type"] == 300);
                Assert.True(JsonNode.DeepEquals(firstAttendance, await Send(client, leaderToken, leaderKey, attend)));

                clock.Now = clock.Now.AddDays(1);
                var secondAttendance = await Send(client, leaderToken, leaderKey, attend.Replace("cKey=attend", "cKey=attend-next"));
                Assert.Equal(1, (int)secondAttendance["ydayAttendCnt"]!);
                Assert.Equal(1, (int)secondAttendance["tdayAttendCnt"]!);
            }

            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                var before = await Send(client, leaderToken, leaderKey, $"GetMyAllianceInfo?guID={guild}&lastReqID=0");
                Assert.Equal(2, (int)before["cMemCnt"]!);
                await admin.ResetAsync(secondId);
                var after = await Send(client, leaderToken, leaderKey, $"GetMyAllianceInfo?guID={guild}&lastReqID=0");
                Assert.Equal(1, (int)after["cMemCnt"]!);
                Assert.Equal(1L, (long)Assert.Single(after["mems"]!.AsArray())!["uID"]!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AllianceRelayScoresAndRewardsSurviveRestartAndTrainingDoesNotCreateRuns()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3) { Now = new DateTimeOffset(2026, 9, 13, 4, 14, 55, TimeSpan.Zero) };
        string playerToken, playerKey, finish;
        JsonObject firstResult;
        try
        {
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (playerToken, playerKey) = await CreateAccountAsync(server, client);
                var created = await Send(client, playerToken, playerKey, $"CreateAlliance?country=cn&guildName={AllianceText("Relay")}&cKey=create");
                var guild = (long)created["guID"]!;
                var lobby = await Send(client, playerToken, playerKey, "EnterAlliancePveLobby?");
                Assert.Equal((int)AllianceBattleMode.Relay, (int)lobby["ty"]!);
                Assert.Equal(10, (int)lobby["battleGroupInfo"]!["startAllianceBattleDiffTime"]!);

                var hero = AllianceText("3");
                var training = await Send(client, playerToken, playerKey, $"StartAlliancePveTrain?aId={guild}&ty=2&chapter=23&heroGroupIDList={hero}&cKey=train");
                Assert.Equal(152601, (int)training["stageID"]!);
                Assert.Equal(21, training["data"]!.AsArray().Count);
                Assert.False(training.ContainsKey("gameKey"));
                var repeated = await Send(client, playerToken, playerKey,
                    $"StartAlliancePveTrain?aId={guild}&ty=2&chapter=23&heroGroupIDList={hero}&cKey=again");
                Assert.True(JsonNode.DeepEquals(training, repeated));

                var startText = $"StartAlliancePve?aId={guild}&ty=6&heroGroupIDList={hero}&cKey=start";
                var armed = await Send(client, playerToken, playerKey, startText);
                Assert.Equal(740101, (int)armed["stageID"]!);
                Assert.Equal(7, armed["data"]!.AsArray().Count);
                Assert.Contains(armed["data"]!.AsArray(), row => (int?)row?["mobID"] == 532740101 && (int?)row?["score"] == 50);
                Assert.True(JsonNode.DeepEquals(armed, await Send(client, playerToken, playerKey, startText)));

                finish = $"FinishAlliancePve?aId={guild}&stageID=740101&gameKey={armed["gameKey"]}" +
                    "&ty=6&cs=15518674&clearStep=22&teamBuffPreset=2&finishStage=1&cKey=settlement";
                firstResult = await Send(client, playerToken, playerKey, finish);
                Assert.Equal(7, (int)firstResult["ty"]!);
                Assert.Equal(22, (int)firstResult["todayInfiniteChallengeHighestStep"]!);
                Assert.Contains(firstResult["rewardList"]!.AsArray(), row => (int?)row?["type"] == 3);
                Assert.Contains(firstResult["updateItemList"]!.AsArray(), row => (int?)row?["id"] == 1230001);
                Assert.True(JsonNode.DeepEquals(firstResult, await Send(client, playerToken, playerKey, finish)));
            }

            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                Assert.True(JsonNode.DeepEquals(firstResult, await Send(client, playerToken, playerKey, finish)));
                var lobby = await Send(client, playerToken, playerKey, "EnterAlliancePveLobby?");
                Assert.Equal(15518674, (long)lobby["iScore"]!);
                Assert.Equal(22, (int)lobby["todayInfiniteChallengeHighestStep"]!);
                Assert.Equal(2, (int)lobby["usedTeamBuffPreset"]!["6"]!);
                Assert.Equal(15518674, (long)Assert.Single(lobby["abpRank"]!.AsArray())!["score"]!);
                Assert.Equal(1, (int)lobby["abpMyRank"]!);

                var guild = (long)firstResult["guID"]!;
                var originalGold = (long)lobby["ugi"]!["gcoin"]!;
                var retry = $"StartAlliancePve?aId={guild}&ty=7&heroGroupIDList={AllianceText("3")}&cKey=retry";
                var replay = await Send(client, playerToken, playerKey, retry);
                Assert.Equal(originalGold - 30_000, (long)replay["ugi"]!["gcoin"]!);
                Assert.True(JsonNode.DeepEquals(replay, await Send(client, playerToken, playerKey, retry)));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AllianceDominationKeepsASeasonRegistrationWithoutInventingAnOpponent()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3) { Now = new DateTimeOffset(2026, 9, 10, 16, 0, 0, TimeSpan.Zero) };
        string token, key;
        long guild;
        try
        {
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var created = await Send(client, token, key, $"CreateAlliance?country=cn&guildName={AllianceText("Domination")}&cKey=create");
                guild = (long)created["guID"]!;
                var lobby = await Send(client, token, key, "GetAllianceDominationInfo?");
                Assert.Equal(202637, (int)lobby["adInfo"]!["seasonID"]!);
                Assert.Equal(1789052400L, (long)lobby["adInfo"]!["openTime"]!);
                var phases = lobby["adInfo"]!["timeTable"]!["3"]!.AsArray();
                Assert.Equal(9, phases.Count);
                Assert.Equal(1789203600L, (long)phases[0]!["startTime"]!);
                Assert.Equal(1789437600L, (long)phases[^1]!["endTime"]!);

                var apply = $"MatchAllianceDomination?guID={guild}&tg=2&cKey=register";
                var registered = await Send(client, token, key, apply);
                Assert.Equal(2, (int)registered["adMatchOrder"]!["tg"]!);
                Assert.Equal(0, (int)registered["isMatched"]!);
                Assert.Empty(registered["adGameInfo"]!["allianceList"]!.AsArray());
                Assert.True(JsonNode.DeepEquals(registered, await Send(client, token, key, apply)));
                var changed = await Send(client, token, key, $"ChangeAllianceDominationTimeGroup?guID={guild}&tg=3&cKey=update");
                Assert.Equal(3, (int)changed["tg"]!);
            }
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var lobby = await Send(client, token, key, "GetAllianceDominationInfo?");
                Assert.Equal(3, (int)lobby["adMatchOrder"]!["tg"]!);
                var cancelled = await Send(client, token, key, $"CancelMatchAllianceDomination?guID={guild}&cKey=cancel");
                Assert.Equal(0, (int)cancelled["tg"]!);
                Assert.Empty((await Send(client, token, key, "GetAllianceDominationTopRankPerPage?page=1"))["adTopRankList"]!.AsArray());
                using var scope = server.Services.CreateScope();
                var contexts = scope.ServiceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<MFFemulator.Infrastructure.Persistence.GameDbContext>>();
                await using var db = await contexts.CreateDbContextAsync();
                var retained = Assert.Single(db.AllianceDominationRegistrations);
                Assert.Equal(guild, retained.AllianceId);
                Assert.Equal(3, retained.TimeGroup);
                Assert.NotNull(retained.WithdrawnAt);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static string AllianceText(string value) =>
        Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
}
