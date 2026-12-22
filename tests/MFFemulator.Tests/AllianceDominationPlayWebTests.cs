using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task AllianceDominationDeckBatchesPreserveSlotsAndDoNotReplayAnOlderPreset()
    {
        var directory = TemporaryDirectory();
        try
        {
            GameSession first;
            long guild;
            string firstSave;
            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                first = await Open(admin, "Domination deck A");
                guild = await CreateWeeklyAllianceAsync(client, first, "Deck side A");
                var other = await Open(admin, "Domination deck B");
                await CreateWeeklyAllianceAsync(client, other, "Deck side B");
                await admin.ExecuteAsync(first.Binding, (account, _) =>
                {
                    account.Progress.Add(new AccountProgress
                    {
                        Name = "allianceDominationDecks", AccountId = account.Id,
                        ValueJson = """[{"deckNo":0,"firstDeck":[0,0,0],"secondDeck":[0,0,0],"oldExtension":21}]""",
                    });
                    return new JsonObject();
                });
                firstSave = Presets("0:3-0-0-0-1-0,29:0-0-3-0-0-0", "presets-first");
                var saved = await FriendSend(client, first, firstSave);
                Assert.Equal(new[] { 0, 1, 0 }, Deck(saved, 0)["secondDeck"]!.AsArray().Select(value => (int)value!));
                Assert.Equal(new[] { 0, 0, 3 }, Deck(saved, 29)["firstDeck"]!.AsArray().Select(value => (int)value!));
                Assert.Equal(21, (int?)Deck(saved, 0)["oldExtension"]);
                Assert.Empty((await FriendSend(client, other, "GetAllianceDominationInfo?"))["deckList"]!.AsArray());
                var update = Presets("0:0-0-0-0-0-0", "presets-clear");
                var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using (var db = await factory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("""
                        CREATE TRIGGER abort_domination_deck BEFORE UPDATE ON Progress
                        WHEN NEW.Name = 'allianceDominationDecks' BEGIN SELECT RAISE(ABORT, 'fixture'); END
                        """);
                await AssertTimelineRejected(client, first, update);
                var prior = await FriendSend(client, first, "GetAllianceDominationInfo?");
                Assert.Equal(3, (int?)Deck(prior, 0)["firstDeck"]![0]);
                await using (var db = await factory.CreateDbContextAsync())
                    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER abort_domination_deck");
                var clear = await FriendSend(client, first, update);
                Assert.Equal(new[] { 0, 0, 0 }, Deck(clear, 0)["firstDeck"]!.AsArray().Select(value => (int)value!));
                Assert.Equal(0, (int?)Deck(clear, 0)["secondDeck"]![1]);
            }

            await using (var server = new WarServer(directory))
            using (var client = server.CreateClient())
            {
                var late = await FriendSend(client, first, firstSave);
                Assert.Equal(0, (int?)Deck(late, 0)["firstDeck"]![0]);
                Assert.Equal(21, (int?)Deck(late, 0)["oldExtension"]);
                Assert.Equal(3, (int?)Deck(late, 29)["firstDeck"]![2]);
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                await admin.SelectAsync(first.Binding.AccountId);
                await admin.ResetAsync(first.Binding.AccountId);
                await AssertTimelineRejected(client, first, firstSave);
                var reset = await admin.OpenSelectedGameSessionAsync();
                Assert.Empty((await FriendSend(client, reset, "GetAllianceDominationInfo?"))["deckList"]!.AsArray());
            }

            string Presets(string changes, string key) =>
                $"UpdateDeckAllianceDomination?uID={first.Binding.AccountId}&guID={guild}&updateDeck={AllianceText(changes)}&cKey={key}";
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static JsonNode Deck(JsonObject reply, int id) =>
            Assert.Single(reply["deckList"]!.AsArray(), row => (int?)row?["deckNo"] == id)!;
    }

    [Fact]
    public async Task AllianceDominationPairsRealAlliancesAndRetainsAnUnpairedRegistration()
    {
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3) { Now = new(2026, 9, 10, 16, 0, 0, TimeSpan.Zero) };
        GameSession first, second, unpaired;
        long firstGuild, secondGuild;
        const string lobbyRequest = "GetAllianceDominationInfo?";
        const string phaseClaim = "GetAllianceDominationPhaseReward?cKey=phase";
        const string finalClaim = "GetAllianceDominationFinishReward?cKey=final";
        try
        {
            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                first = await Open(admin, "Domination side A");
                second = await Open(admin, "Domination side B");
                unpaired = await Open(admin, "Domination bye");
                firstGuild = await CreateWeeklyAllianceAsync(client, first, "A defenders");
                secondGuild = await CreateWeeklyAllianceAsync(client, second, "B defenders");
                var third = await CreateWeeklyAllianceAsync(client, unpaired, "Unpaired");
                var secondMember = await Open(admin, "Second defending member");
                await Request(secondMember, $"JoinAlliance?guID={secondGuild}&cKey=domination-peer-join");
                await Request(second, $"DecideAllianceReqJoin?guID={secondGuild}&id=1&targetID={secondMember.Binding.AccountId}" +
                    "&decide=1&cKey=domination-peer-accept");
                foreach (var pair in new[] { (first, firstGuild), (second, secondGuild), (unpaired, third) })
                {
                    var reg = await Request(pair.Item1, $"MatchAllianceDomination?guID={pair.Item2}&tg=3&cKey=register");
                    Assert.Equal(0, (int?)reg["isMatched"]);
                }
                var schedule = (await Request(first, lobbyRequest))["adInfo"]!["timeTable"]!["3"]!.AsArray();
                clock.Now = DateTimeOffset.FromUnixTimeSeconds((long)schedule[0]!["startTime"]!);
                var bye = await Request(unpaired, lobbyRequest);
                Assert.Equal(3, (int?)bye["tg"]);
                Assert.Equal(0, (int?)bye["isMatched"]);
                var game = await Request(first, lobbyRequest);
                Assert.Equal(1, (int?)game["isMatched"]);
                Assert.Equal(new[] { firstGuild, secondGuild }, game["adGameInfo"]!["allianceList"]!.AsArray()
                    .Select(row => (long)row!["guID"]!).Order());
                Assert.Equal(13, game["adGameInfo"]!["areaList"]!.AsArray().Count);
                Assert.Equal(firstGuild, OwnerOf(game, 2));
                Assert.Equal(secondGuild, OwnerOf(game, 10));
                Assert.Equal(0, OwnerOf(game, 1));

                var characters = (await admin.LoadGameAccountAsync(first.Binding))!.Characters;
                var hero = AllianceText(JsonNode.Parse(characters[0].DetailsJson)!["gid"]!.ToString());
                var guard = $"ChangeAllianceDominationDefense?area=2&orderNo=1&heroListFirst={hero}&heroListSecond=&cKey=guard";
                await Request(first, guard);
                var defender = Assert.Single((await Request(first, "GetAllianceDominationDefenseList?area=2"))["adAreaDef"]!["defList"]!.AsArray());
                Assert.Equal(first.Binding.AccountId, (long?)defender?["uID"]);
                var attack = $"StartAllianceDomination?area=1&targetOrderNo=1&targetGUID=0&targetUID=1&heroListFirst={hero}&heroListSecond=&cKey=attack";
                var start = await Request(first, attack);
                Assert.Equal(320101, (int?)start["stageID"]);
                Assert.True(JsonNode.DeepEquals(start, await Request(first, attack)));
                var finish = $"FinishAllianceDomination?gameKey={start["gameKey"]}&finish=1&clearTime=60";
                var conquered = await Request(first, finish);
                Assert.Equal(firstGuild, OwnerOf(conquered, 1));
                Assert.Equal(1, (int?)conquered["adCurTotalPlayCount"]);
                Assert.True(JsonNode.DeepEquals(conquered, await Request(first, finish)));
                Assert.Equal(firstGuild, OwnerOf(await Request(second, lobbyRequest), 1));
                var rewardCheck = await Request(first, "GetAllianceDominationRewardCheck?");
                Assert.Equal(2, (int?)rewardCheck["adConquredArea"]);
                Assert.Equal(1, (int?)rewardCheck["adWinCount"]);
                Assert.Equal(1, (int?)rewardCheck["adCurTotalPlayCount"]);
                var attemptMail = Assert.Single((await Request(first, "GetMailList?"))["mailList"]!.AsArray(),
                    row => (int?)row?["sType"] == 86)!;
                Assert.Equal(23, (int?)attemptMail["aID"]);
                Assert.Equal(10, (int?)attemptMail["aQty"]);
                Assert.DoesNotContain((await Request(second, "GetMailList?"))["mailList"]!.AsArray(),
                    row => (int?)row?["sType"] == 86);

                clock.Now = DateTimeOffset.FromUnixTimeSeconds((long)schedule[0]!["endTime"]!);
                var closed = await Request(first, lobbyRequest);
                Assert.Equal(3, (int?)closed["adRank"]?["rankPoint"]);
                var phase = await Request(first, phaseClaim);
                Assert.True((bool?)phase["isGetReward"]);
                Assert.Equal(22, (int?)phase["reward"]?["value"]);
                Assert.Equal(40, (int?)phase["reward"]?["qty"]);
                Assert.True(JsonNode.DeepEquals(phase, await Request(first, phaseClaim)));
                Assert.False((bool?)(await Request(first, phaseClaim + "-different"))["isGetReward"]);

                clock.Now = DateTimeOffset.FromUnixTimeSeconds((long)schedule[1]!["startTime"]!);
                foreach (var area in new[] { 4, 7 })
                {
                    var npc = await Request(first, $"StartAllianceDomination?area={area}&targetOrderNo=1&targetGUID=0&targetUID=1" +
                        $"&heroListFirst={hero}&heroListSecond=&cKey=route-{area}");
                    await Request(first, $"FinishAllianceDomination?gameKey={npc["gameKey"]}&finish=1&clearTime=60");
                }
                var opponentHero = (await admin.LoadGameAccountAsync(second.Binding))!.Characters[0];
                var opponentGroup = AllianceText(JsonNode.Parse(opponentHero.DetailsJson)!["gid"]!.ToString());
                await Request(second, $"ChangeAllianceDominationDefense?area=10&orderNo=1&heroListFirst={opponentGroup}" +
                    "&heroListSecond=&cKey=opposing-defender");
                await Request(secondMember, $"ChangeAllianceDominationDefense?area=10&orderNo=2&heroListFirst={opponentGroup}" +
                    "&heroListSecond=&cKey=opposing-second-defender");
                var pvp = $"StartAllianceDomination?area=10&targetOrderNo=1&targetGUID={secondGuild}&targetUID={second.Binding.AccountId}" +
                    $"&heroListFirst={hero}&heroListSecond=&cKey=physical";
                var pvpStart = await Request(first, pvp + "-loss");
                var defenderSnapshot = Assert.Single(pvpStart["adOpponent"]!["heroListFirst"]!.AsArray());
                Assert.Equal(opponentHero.CharacterId, (long?)defenderSnapshot?["id"]);
                Assert.Equal(second.Binding.AccountId, (long?)pvpStart["adOpponent"]?["uID"]);
                var loss = await Request(first, $"FinishAllianceDomination?gameKey={pvpStart["gameKey"]}&finish=2&clearTime=60");
                Assert.Equal(secondGuild, OwnerOf(loss, 10));
                pvpStart = await Request(first, pvp + "-win");
                var victory = await Request(first, $"FinishAllianceDomination?gameKey={pvpStart["gameKey"]}&finish=1&clearTime=60");
                Assert.Equal(secondGuild, OwnerOf(victory, 10));
                var remaining = await Request(first, "GetAllianceDominationDefenseList?area=10");
                Assert.Equal(secondMember.Binding.AccountId,
                    (long?)Assert.Single(remaining["adAreaDef"]!["defList"]!.AsArray())?["uID"]);
                pvpStart = await Request(first,
                    $"StartAllianceDomination?area=10&targetOrderNo=2&targetGUID={secondGuild}&targetUID={secondMember.Binding.AccountId}" +
                    $"&heroListFirst={hero}&heroListSecond=&cKey=physical-last-guard");
                victory = await Request(first, $"FinishAllianceDomination?gameKey={pvpStart["gameKey"]}&finish=1&clearTime=60");
                Assert.Equal(firstGuild, OwnerOf(victory, 10));
                var afterVictory = await Request(first, "GetAllianceDominationRewardCheck?");
                Assert.Equal(5, (int?)afterVictory["adWinCount"]);
                Assert.Equal(6, (int?)afterVictory["adCurTotalPlayCount"]);
                Assert.Equal(3, (await Request(first, "GetMailList?"))["mailList"]!.AsArray()
                    .Count(row => (int?)row?["sType"] == 86));

                clock.Now = DateTimeOffset.FromUnixTimeSeconds((long)schedule[3]!["startTime"]!);
                var lateFinish = await Request(first, finish + "&cKey=replayed");
                Assert.Equal(firstGuild, OwnerOf(lateFinish, 10));
                Assert.Equal(0, (int?)lateFinish["adCurTotalPlayCount"]);
                Assert.Equal(5, (int?)lateFinish["adWinCount"]);

                clock.Now = DateTimeOffset.FromUnixTimeSeconds((long)schedule[^1]!["endTime"]!);
                var final = await Request(first, finalClaim);
                Assert.True((bool?)final["isGetRankReward"]);
                Assert.True((bool?)final["isGetAttackReward"]);
                Assert.Equal(1, (int?)final["adMyRecord"]?["rwfl"]);
                Assert.Equal(3, final["attackReward"]!.AsArray().Count);
                Assert.Equal(3_000_000, (int?)final["rankReward"]?["qty"]);
                Assert.Equal(2, final["adGameInfo"]!["finalResult"]!.AsArray().Count);
                var dbFactory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
                await using var db = await dbFactory.CreateDbContextAsync();
                Assert.Single(await db.AllianceDominationMatches.ToArrayAsync());
                Assert.Equal(30_000, (await db.Alliances.SingleAsync(row => row.Id == firstGuild)).ShopExperience);

                Task<JsonObject> Request(GameSession session, string request) =>
                    Send(client, session.Binding.Token, session.PacketKey, request);
            }

            await using (var server = new WarServer(directory, clock: clock))
            using (var client = server.CreateClient())
            {
                var recovered = await FriendSend(client, first, lobbyRequest);
                Assert.Equal(firstGuild, OwnerOf(recovered, 1));
                var repeated = await FriendSend(client, first, finalClaim + "-after-restart");
                Assert.False((bool?)repeated["isGetRankReward"]);
                Assert.False((bool?)repeated["isGetAttackReward"]);
                var mails = (await FriendSend(client, first, "GetMailList?"))["mailList"]!.AsArray();
                var contribution = mails.Where(row => (int?)row?["sType"] == 234).ToArray();
                Assert.Equal(3, contribution.Length);
                var box = Assert.Single(contribution, row => (int?)row?["aID"] == 13620)!;
                var delivered = await FriendSend(client, first,
                    $"AcquireMailItem?mailNo={box["no"]}&chosenType=0&pickItemID=-1&cKey=domination-contribution");
                Assert.NotEmpty(delivered["attachList"]!.AsArray());
                var result = await FriendSend(client, second, finalClaim);
                Assert.True((bool?)result["isGetRankReward"]);
                Assert.False((bool?)result["isGetAttackReward"]);
                Assert.Equal(2_000_000, (int?)result["rankReward"]?["qty"]);
                var ranks = (await FriendSend(client, first, "GetAllianceDominationTopRankPerPage?page=1"))["adTopRankList"]!.AsArray();
                Assert.Equal(new[] { firstGuild, secondGuild }, ranks.Select(row => (long)row!["guID"]!));
                Assert.Equal(0, (int?)(await FriendSend(client, unpaired, lobbyRequest))["isMatched"]);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static long OwnerOf(JsonObject lobby, int area) =>
        (long)Assert.Single(lobby["adGameInfo"]!["areaList"]!.AsArray(), row => (int?)row?["area"] == area)!["owner"]!;
}
