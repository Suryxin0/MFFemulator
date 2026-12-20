using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task TeamBattleArenaUsesRealOpponentsAndPersistsBothHistoriesWithDailyRewards()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        const string viewerDeck = "3,1,7-0,0,0-0,0,0-0,0,0-0,0,0";
        const string opponentDeck = "7,3,1-0,0,0-0,0,0-0,0,0-0,0,0";
        const string ranking = "GetTeamBattleArenaRanking?seasonNo=0&league=1&page=0";
        try
        {
            string token, key, opponentSession, opponentPacket, firstFinish;
            long opponentId;
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var administration = server.Services.GetRequiredService<AccountAdministration>();
                opponentId = await administration.CreateAsync("Saved arena opponent");
                await administration.SelectAsync(opponentId);
                var opponent = await administration.OpenSelectedGameSessionAsync();
                opponentSession = opponent.Binding.Token;
                opponentPacket = opponent.PacketKey;
                await administration.CreateAsync("Account without a saved arena lineup");

                await Send(client, token, key, $"SaveTeamBattleArenaDeck?deck={ArenaDeck(viewerDeck)}&cKey=viewer-lineup");
                await Send(client, opponentSession, opponentPacket,
                    $"SaveTeamBattleArenaDeck?deck={ArenaDeck(opponentDeck)}&hiddenDeckIdx=1&cKey=opponent-lineup");
                Assert.Empty((await Send(client, token, key, ranking))["ranking"]!.AsArray());

                var matched = await Send(client, token, key, "MatchingTeamBattleArena?isRematch=0&cKey=initial-arena-match");
                var peer = Assert.Single(matched["matchingList"]!.AsArray())!;
                Assert.Equal(opponentId, (long)peer["uID"]!);
                Assert.Equal(1, (int)peer["hiddenDeckIdx"]!);
                Assert.Equal(opponentDeck, Encoding.ASCII.GetString(Convert.FromBase64String((string)peer["deckSettingInfo"]!)));
                Assert.Equal(3, peer["heroInfo"]![0]!["heroList"]!.AsArray().Count);
                var gold = (long)matched["ugi"]!["gcoin"]!;

                const string rematch = "MatchingTeamBattleArena?isRematch=1&cKey=paid-arena-rematch";
                var paid = await Send(client, token, key, rematch);
                Assert.Equal(1, (int)paid["changeOpponentCount"]!);
                Assert.Equal(gold - 500, (long)paid["ugi"]!["gcoin"]!);
                Assert.True(JsonNode.DeepEquals(paid, await Send(client, token, key, rematch)));

                var started = await Send(client, token, key,
                    $"StartTeamBattleArena?opponentUID={opponentId}&usedHeroData=MywxLDc%3D&cKey=arena-start-1");
                Assert.Equal(opponentId, (long)started["opponentData"]!["uID"]!);
                firstFinish = $"FinishTeamBattleArena?gameKey={(long)started["gameKey"]!}&finishType=1&clearTime=80&roundResult=28&usedHeroData=MywxLDc%3D&cKey=arena-finish-1";
                var rewarded = await Send(client, token, key, firstFinish);
                Assert.Equal(1_025, (int)rewarded["score"]!);
                Assert.Equal(25, (int)rewarded["userScoreChange"]!);
                Assert.Equal(1, (int)rewarded["gameResult"]!);
                AssertReward(rewarded, 100);
                Assert.True(JsonNode.DeepEquals(rewarded, await Send(client, token, key, firstFinish)));

                for (var battle = 2; battle <= 6; battle++)
                {
                    await Send(client, token, key, $"MatchingTeamBattleArena?isRematch=0&cKey=arena-match-{battle}");
                    var next = await Send(client, token, key, $"StartTeamBattleArena?opponentUID={opponentId}&cKey=arena-start-{battle}");
                    var finished = await Send(client, token, key,
                        $"FinishTeamBattleArena?gameKey={(long)next["gameKey"]!}&finishType={(battle == 2 ? 2 : 1)}&clearTime=90&roundResult=0&cKey=arena-finish-{battle}");
                    AssertReward(finished, battle == 2 ? 50 : battle <= 5 ? 100 : 0);
                }

                var standings = await Send(client, token, key, ranking);
                Assert.Equal(1_105, (int)Assert.Single(standings["ranking"]!.AsArray())!["score"]!);
                var defenseHistory = await Send(client, opponentSession, opponentPacket, "GetTeamBattleArenaHistory?");
                Assert.Empty(defenseHistory["myHistory"]!.AsArray());
                Assert.Equal(6, defenseHistory["opponentHistory"]!.AsArray().Count);
                Assert.False((bool)defenseHistory["opponentHistory"]![0]!["isWin"]!);
                Assert.Equal(0, (int)defenseHistory["opponentHistory"]![0]!["addScore"]!);
            }

            clock.Now = clock.Now.AddDays(1);
            await using var restarted = new WarServer(directory, clock: clock);
            using var resumed = restarted.CreateClient();
            var history = await Send(resumed, token, key, "GetTeamBattleArenaHistory?");
            Assert.Equal(6, history["myHistory"]!.AsArray().Count);
            Assert.Equal(0, (int)(await Send(resumed, token, key, "GetTeamBattleArenaInfo?"))["teamBattleArenaInfo"]!["todayPlayCount"]!);
            var replay = await Send(resumed, token, key, firstFinish);
            Assert.Equal(1_105, (int)replay["score"]!);
            Assert.Equal(450, (int)Assert.Single(replay["updateItemList"]!.AsArray())!["qty"]!);
            var login = await Send(resumed, token, key, "Login?");
            Assert.Equal(5, (int)login["userTeamBattleArenaInfo"]!["totalWinCount"]!);
            Assert.Equal(0, (int)login["userTeamBattleArenaInfo"]!["todayPlayCount"]!);

            await Send(resumed, token, key, "MatchingTeamBattleArena?isRematch=0&cKey=next-day-match");
            var newDayPlay = await Send(resumed, token, key, $"StartTeamBattleArena?opponentUID={opponentId}&cKey=next-day-start");
            var restartedAdministration = restarted.Services.GetRequiredService<AccountAdministration>();
            await restartedAdministration.ResetAsync(opponentId);
            var newDayFinish = await Send(resumed, token, key,
                $"FinishTeamBattleArena?gameKey={(long)newDayPlay["gameKey"]!}&finishType=2&clearTime=96&roundResult=0&cKey=next-day-finish");
            AssertReward(newDayFinish, 50);
            Assert.Equal(1, (int)newDayFinish["teamBattleArenaInfo"]!["todayPlayCount"]!);
            Assert.Empty((await Send(resumed, token, key, "MatchingTeamBattleArena?isRematch=0&cKey=opponent-reset-match"))["matchingList"]!.AsArray());
            await restartedAdministration.SelectAsync(opponentId);
            var replacement = await restartedAdministration.OpenSelectedGameSessionAsync();
            var replacementHistory = await Send(resumed, replacement.Binding.Token, replacement.PacketKey, "GetTeamBattleArenaHistory?");
            Assert.Empty(replacementHistory["opponentHistory"]!.AsArray());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static string ArenaDeck(string deck) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(deck)));

        static void AssertReward(JsonObject finish, int quantity)
        {
            var rows = finish["attachedItemList"]!.AsArray();
            if (quantity == 0)
            {
                Assert.Empty(rows);
                return;
            }
            var item = Assert.Single(rows)!;
            Assert.Equal(334, (int)item["value"]!);
            Assert.Equal(quantity, (int)item["qty"]!);
        }
    }
}
