using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.CinematicBattle;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task LegendaryBattleGrowthSnapshotsActualHeroAndUsesTotalForNewRecordsAndReward()
    {
        const int stage = 361001, group = 26, form = 1002646, bonus = 3610014;
        const long previousBest = 2_299_999;
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory, _ => 0, new BattleClock(3));
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            var store = server.Services.GetRequiredService<IGameMasterStore>();
            var initialHero = server.Services.GetRequiredService<HeroGrowthContent>().Summons[group].Hero;
            await store.ExecuteManagementAsync(1, "cinematic-growth-test", (account, _) =>
            {
                var fragment = account.Progress.Single(row => row.Name == "stagePlayInfo");
                var info = JsonNode.Parse(fragment.ValueJson)!;
                info["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 540203, ["cc"] = 1, ["br"] = 0 });
                fragment.ValueJson = info.ToJsonString();
                var term = account.Progress.SingleOrDefault(row => row.Name == "termServiceList");
                var terms = term is null ? new JsonArray() : JsonNode.Parse(term.ValueJson)!.AsArray();
                terms.Add(new JsonObject { ["abilityID"] = 11018, ["value"] = 2, ["expireTime"] = 4_102_412_400L });
                if (term is null)
                    account.Progress.Add(new AccountProgress { AccountId = 1, Name = "termServiceList", ValueJson = terms.ToJsonString() });
                else term.ValueJson = terms.ToJsonString();
                var hero = initialHero.DeepClone().AsObject();
                hero["grade"] = 6;
                hero["aLv"] = 3;
                account.Characters.Add(new AccountCharacter { AccountId = 1, CharacterId = form, Level = 40, DetailsJson = hero.ToJsonString() });
                account.Progress.Add(new AccountProgress { AccountId = 1, Name = CinematicBattleService.ScoreField,
                    ValueJson = new JsonObject { [stage.ToString()] = previousBest }.ToJsonString() });
                return new GameMasterMutation<bool>(true, "");
            });

            var first = await Send(client, token, key, $"StartCinematicBattle?stageID={stage}&cKey=growth-first");
            var lower = await Send(client, token, key,
                $"FinishCinematicBattle?finishType=1&gameKey={first["gameKey"]}&bScore=1654998");
            Assert.Equal(645_000, (long)lower["gScore"]!);
            Assert.Equal(previousBest, (long)lower["myRank"]!["score"]!);
            Assert.DoesNotContain(bonus, Claimed(lower));

            var second = await Send(client, token, key, $"StartCinematicBattle?stageID={stage}&cKey=growth-second");
            await store.ExecuteManagementAsync(1, "cinematic-growth-during-battle", (account, _) =>
            {
                var hero = account.Characters.Single(row => row.CharacterId == form);
                var details = JsonNode.Parse(hero.DetailsJson)!;
                details["aLv"] = 6;
                hero.DetailsJson = details.ToJsonString();
                hero.Level = 80;
                return new GameMasterMutation<bool>(true, "");
            });
            var finish = $"FinishCinematicBattle?finishType=1&gameKey={second["gameKey"]}&bScore=1655000";
            var threshold = await Send(client, token, key, finish);
            Assert.Equal(1_655_000, (long)threshold["bScore"]!);
            Assert.Equal(645_000, (long)threshold["gScore"]!);
            Assert.Equal(2_300_000, (long)threshold["myRank"]!["score"]!);
            Assert.Contains(bonus, Claimed(threshold));

            var third = await Send(client, token, key, $"StartCinematicBattle?stageID={stage}&cKey=growth-third");
            var capped = await Send(client, token, key,
                $"FinishCinematicBattle?finishType=1&gameKey={third["gameKey"]}&bScore=1655000");
            Assert.Equal(860_000, (long)capped["gScore"]!);
            Assert.DoesNotContain(capped["bonusRewardList"]!.AsArray(), row => (int?)row?["value"] == 2162);
            var rank = await Send(client, token, key, $"ViewCinematicBattleRank?stageID={stage}");
            Assert.Equal(2_515_000, (long)Assert.Single(rank["topRank"]!.AsArray())!["score"]!);
            Assert.True(JsonNode.DeepEquals(threshold, await Send(client, token, key, finish)));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static IEnumerable<int> Claimed(JsonObject response) => response["cinematicRewardList"]!["cmbrl"]!.AsArray()
            .Where(row => (int?)row?["cmstageID"] == stage).SelectMany(row => row!["cmbridl"]!.AsArray()).Select(row => (int)row!);
    }

    [Fact]
    public async Task LegendaryBattleEarnedIconAndLocalRankPersistAcrossRestartAndReset()
    {
        const int stage = 361803, icon = 8150, previouslyUnlockedIcon = 8347;
        const string rankRequest = "ViewCinematicBattleRank?stageID=361803";
        const string select = "SetRepIcon?itemId=8150&cKey=select-icon";
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string aToken, aKey, useIcon, finishRequest;
            long secondId;
            JsonObject activated, selected, finishReceipt;
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                (aToken, aKey) = await CreateAccountAsync(server, client);
                var admin = server.Services.GetRequiredService<AccountAdministration>();
                secondId = await admin.CreateAsync("Other Legendary Battle player");
                await admin.SelectAsync(secondId);
                var other = await admin.OpenSelectedGameSessionAsync();

                foreach (var id in new[] { 1L, secondId })
                    await admin.ExecuteManagementAsync(id, "cinematic-icon-test", (account, _) =>
                    {
                        var fragment = account.Progress.Single(row => row.Name == "stagePlayInfo");
                        var info = JsonNode.Parse(fragment.ValueJson)!;
                        foreach (var clear in new[] { 540203, 361802 })
                            info["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = clear, ["cc"] = 1, ["br"] = 0 });
                        fragment.ValueJson = info.ToJsonString();
                        var terms = account.Progress.SingleOrDefault(row => row.Name == "termServiceList");
                        var list = terms is null ? new JsonArray() : JsonNode.Parse(terms.ValueJson)!.AsArray();
                        list.Add(new JsonObject { ["abilityID"] = 11067, ["value"] = 2, ["expireTime"] = 4_102_412_400L });
                        if (terms is null)
                            account.Progress.Add(new AccountProgress { AccountId = id, Name = "termServiceList", ValueJson = list.ToJsonString() });
                        else terms.ValueJson = list.ToJsonString();
                        if (id == secondId)
                        {
                            var saved = account.Progress.SingleOrDefault(row => row.Name == "repIconList");
                            var icons = saved is null ? new JsonArray() : JsonNode.Parse(saved.ValueJson)!.AsArray();
                            if (!icons.Any(row => (int?)row == previouslyUnlockedIcon)) icons.Add(previouslyUnlockedIcon);
                            if (saved is null)
                                account.Progress.Add(new AccountProgress { AccountId = id, Name = "repIconList", ValueJson = icons.ToJsonString() });
                            else saved.ValueJson = icons.ToJsonString();
                        }
                        return new GameMasterMutation<bool>(true, "");
                    });

                var first = await Send(client, aToken, aKey, $"StartCinematicBattle?stageID={stage}&cKey=cinematic-icon-battle");
                var counts = Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"skill\":\"132520401-2\"}")));
                finishRequest = $"FinishCinematicBattle?finishType=1&gameKey={first["gameKey"]}&bScore=1000&saData={counts}";
                finishReceipt = await Send(client, aToken, aKey, finishRequest);
                Assert.Equal(1, (int)finishReceipt["myRank"]!["rank"]!);
                Assert.Contains(finishReceipt["bonusRewardList"]!.AsArray(), reward => (int?)reward?["value"] == icon);

                var mail = Assert.Single((await Send(client, aToken, aKey, "GetMailList?"))["mailList"]!.AsArray(),
                    row => (int?)row?["aID"] == icon)!;
                await Send(client, aToken, aKey, $"AcquireMailItem?mailNo={mail["no"]}&chosenType=0&pickItemID=-1&cKey=icon-mail");
                var gm = server.Services.GetRequiredService<GameMasterService>();
                var item = Assert.Single((await gm.ReadAccountAsync(1))!.Items, row => row.ItemId == icon);
                useIcon = $"UseItem?itemType=324&isn={item.InstanceId}&cKey=use-earned-icon";
                activated = await Send(client, aToken, aKey, useIcon);
                Assert.Equal(icon, (int)activated["repIcon"]!);
                Assert.Equal(0, (long)activated["qty"]!);
                selected = await Send(client, aToken, aKey, select);
                Assert.Equal(icon, (int)selected["repIconId"]!);

                var legacy = await Send(client, other.Binding.Token, other.PacketKey,
                    $"SetRepIcon?itemId={previouslyUnlockedIcon}&cKey=select-icon");
                Assert.Equal(previouslyUnlockedIcon, (int)legacy["repIconId"]!);

                var higher = await Send(client, other.Binding.Token, other.PacketKey,
                    $"StartCinematicBattle?stageID={stage}&cKey=cinematic-icon-battle");
                await Send(client, other.Binding.Token, other.PacketKey,
                    $"FinishCinematicBattle?finishType=1&gameKey={higher["gameKey"]}&bScore=2000");
                var rank = await Send(client, aToken, aKey, rankRequest);
                Assert.Equal(2, (int)rank["myRank"]!["rank"]!);
                Assert.Equal(new[] { secondId, 1L }, rank["topRank"]!.AsArray().Select(row => (long)row!["uID"]!));
                Assert.Equal(icon, (int)rank["topRank"]![1]!["repIconId"]!);
                Assert.Equal(previouslyUnlockedIcon, (int)rank["topRank"]![0]!["repIconId"]!);
                Assert.Empty((await Send(client, aToken, aKey, "ViewCinematicBattleRank?stageID=360101"))["topRank"]!.AsArray());
            }

            await using var restarted = new WarServer(directory, _ => 0, clock);
            using var resumed = restarted.CreateClient();
            Assert.True(JsonNode.DeepEquals(activated, await Send(resumed, aToken, aKey, useIcon)));
            Assert.True(JsonNode.DeepEquals(selected, await Send(resumed, aToken, aKey, select)));
            Assert.True(JsonNode.DeepEquals(finishReceipt, await Send(resumed, aToken, aKey, finishRequest)));
            var login = await Send(resumed, aToken, aKey, "Login?");
            Assert.Equal(icon, (int)login["accountInfo"]!["repIconId"]!);
            Assert.Contains(login["repIconList"]!.AsArray(), item => (int?)item == icon);

            await restarted.Services.GetRequiredService<AccountAdministration>().ResetAsync(secondId);
            var afterReset = await Send(resumed, aToken, aKey, rankRequest);
            Assert.Equal(1, (int)afterReset["myRank"]!["rank"]!);
            Assert.Equal(1000, (long)Assert.Single(afterReset["topRank"]!.AsArray())!["score"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LegendaryBattleExtremeTelemetryAwardsOnlySatisfiedBonusRows()
    {
        var directory = TemporaryDirectory();
        try
        {
            await using var server = new WarServer(directory, _ => 0, new BattleClock(3));
            using var client = server.CreateClient();
            var (token, key) = await CreateAccountAsync(server, client);
            await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "cinematic-telemetry-test",
                (account, _) =>
                {
                    var fragment = account.Progress.Single(row => row.Name == "stagePlayInfo");
                    var stageInfo = JsonNode.Parse(fragment.ValueJson)!;
                    stageInfo["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 540203, ["cc"] = 1, ["br"] = 3 });
                    fragment.ValueJson = stageInfo.ToJsonString();
                    const string field = "termServiceList";
                    var term = account.Progress.SingleOrDefault(row => row.Name == field);
                    if (term is null)
                    {
                        term = new AccountProgress { AccountId = account.Id, Name = field, ValueJson = "[]" };
                        account.Progress.Add(term);
                    }
                    var terms = JsonNode.Parse(term.ValueJson)!.AsArray();
                    terms.Add(new JsonObject { ["abilityID"] = 11026, ["value"] = 2, ["expireTime"] = 4_102_412_400L });
                    term.ValueJson = terms.ToJsonString();
                    return new GameMasterMutation<bool>(true, "");
                });

            var first = await Send(client, token, key, "StartCinematicBattle?stageID=361401&cKey=extreme-1");
            var finish = $"FinishCinematicBattle?finishType=1&gameKey={first["gameKey"]}&bScore=400000&remainHP=50&totalHP=100" +
                $"&data={Encode("{\"mob\":\"995361401-3-996361401-1\",\"cntMob\":4}")}" +
                $"&stdData={Encode("{\"skill\":\"131900601-1\"}")}";
            var cleared = await Send(client, token, key, finish);
            Assert.Equal(new[] { 3614011, 3614012, 3614013, 3614014 }, BonusIds(cleared, 361401));
            Assert.True(JsonNode.DeepEquals(cleared, await Send(client, token, key, finish)));

            var second = await Send(client, token, key, "StartCinematicBattle?stageID=361402&cKey=extreme-2");
            var secondResult = await Send(client, token, key,
                $"FinishCinematicBattle?finishType=1&gameKey={second["gameKey"]}&bScore=400000&clearTime=181" +
                $"&mtdData={Encode("{\"mobID\":\"811361402-12-691361402-13\"}")}" +
                $"&stdData={Encode("{\"skill\":\"131192501-8\"}")}");
            Assert.Equal(new[] { 3614023, 3614024 }, BonusIds(secondResult, 361402));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static string Encode(string json) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes(json)));
        static int[] BonusIds(JsonObject response, int stage) => response["cinematicRewardList"]!["cmbrl"]!.AsArray()
            .Single(row => (int?)row?["cmstageID"] == stage)!["cmbridl"]!.AsArray().Select(row => (int)row!).ToArray();
    }

    [Fact]
    public async Task LegendaryBattleGiftsHeroAndMailsOnlyEligibleClearRewardsAcrossRetriesAndDays()
    {
        const int stage = 360101;
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string token, key, originalFinish;
            JsonObject original;
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                await server.Services.GetRequiredService<IGameMasterStore>().ExecuteManagementAsync(1, "cinematic-test",
                    (account, _) =>
                    {
                        var fragment = account.Progress.Single(row => row.Name == "stagePlayInfo");
                        var progress = JsonNode.Parse(fragment.ValueJson)!;
                        progress["stageClearInfo"]!.AsArray().Add(new JsonObject { ["id"] = 540203, ["cc"] = 1, ["br"] = 3 });
                        fragment.ValueJson = progress.ToJsonString();
                        return new GameMasterMutation<bool>(true, "");
                    });

                const string enter = "EnterCinematicBattle?stageID=360101&cKey=gift";
                var gift = await Send(client, token, key, enter);
                Assert.Equal(1000806, (long)gift["newHeroInfo"]!["id"]!);
                Assert.Equal(6, (int)gift["newHeroInfo"]!["grade"]!);
                Assert.True(JsonNode.DeepEquals(gift, await Send(client, token, key, enter)));
                Assert.Null((await Send(client, token, key, enter.Replace("cKey=gift", "cKey=gift-new")))["newHeroInfo"]);

                var first = await Send(client, token, key, Start(stage, 1));
                Assert.True(JsonNode.DeepEquals(first, await Send(client, token, key, Start(stage, 1))));
                originalFinish = Finish((int)first["gameKey"]!, 1, 1200);
                original = await Send(client, token, key, originalFinish);
                Assert.Equal(37_810, (long)original["gScore"]!);
                Assert.Equal(1529, (int)Assert.Single(original["rewardList"]!.AsArray())!["value"]!);
                Assert.Equal(1056, (int)Assert.Single(original["bonusRewardList"]!.AsArray())!["value"]!);
                Assert.Equal(1, (int)original["cinematicRewardList"]!["cmrc"]!);
                Assert.Equal(2, (int)original["unreadMailCount"]!);
                Assert.True(JsonNode.DeepEquals(original, await Send(client, token, key, originalFinish)));
                var mail = await Send(client, token, key, "GetMailList?");
                Assert.Contains(mail["mailList"]!.AsArray(), row => (int?)row?["aID"] == 1529);
                Assert.Contains(mail["mailList"]!.AsArray(), row => (int?)row?["aID"] == 1056);

                var loss = await Send(client, token, key, Start(stage, 2));
                var failed = await Send(client, token, key, Finish((int)loss["gameKey"]!, 2, 1400));
                Assert.Empty(failed["rewardList"]!.AsArray());
                Assert.Empty(failed["bonusRewardList"]!.AsArray());
                Assert.Equal(0, (long)failed["gScore"]!);
                Assert.Equal(39_010, (long)failed["myRank"]!["score"]!);
                Assert.Equal(1, (int)failed["cinematicRewardList"]!["cmrc"]!);

                for (var attempt = 3; attempt <= 7; attempt++)
                {
                    var started = await Send(client, token, key, Start(stage, attempt));
                    var settled = await Send(client, token, key, Finish((int)started["gameKey"]!, 1, 1000));
                    Assert.Equal(Math.Min(attempt - 1, 5), (int)settled["cinematicRewardList"]!["cmrc"]!);
                    Assert.Empty(settled["bonusRewardList"]!.AsArray());
                    Assert.Equal(attempt == 7 ? 0 : 1, settled["rewardList"]!.AsArray().Count);
                }
            }

            clock.Now = clock.Now.AddDays(1);
            await using var restarted = new WarServer(directory, _ => 0, clock);
            using var resumed = restarted.CreateClient();
            Assert.True(JsonNode.DeepEquals(original, await Send(resumed, token, key, originalFinish)));
            var lobby = await Send(resumed, token, key, "GetCinematicBattleInfo?");
            Assert.Equal(0, (int)lobby["cinematicRewardList"]!["cmrc"]!);
            Assert.Contains(lobby["cinematicRewardList"]!["cmbrl"]!.AsArray(), row => (int?)row?["cmstageID"] == stage);
            var unlocked = await Send(resumed, token, key, Start(360201, 8));
            Assert.True((int)unlocked["gameKey"]! > 0);
            var daily = await Send(resumed, token, key, Finish((int)unlocked["gameKey"]!, 1, 800));
            Assert.Single(daily["rewardList"]!.AsArray());
            Assert.Equal(1, (int)daily["cinematicRewardList"]!["cmrc"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static string Start(int stageId, int nonce) => $"StartCinematicBattle?stageID={stageId}&cKey=cine-{nonce}";
        static string Finish(int gameKey, int finishType, int score) =>
            $"FinishCinematicBattle?finishType={finishType}&gameKey={gameKey}&bScore={score}&clearTime=200&remainHP=80&totalHP=100&totalAttackedCount=2";
    }
}
