using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class WarWebTests
{
    [Fact]
    public async Task TeamBattleArenaLineupAndHiddenTeamPersistIndependentlyAcrossRestart()
    {
        const string teams = "3,1,7-0,0,0-0,0,0-0,0,0-0,0,0";
        var original = $"SaveTeamBattleArenaDeck?deck={Encode(teams)}&teamBuffPreset={Encode("1-2-3-0-0")}&hiddenDeckIdx=1&cKey=first-arena-roster";
        const string setHidden = "SaveTeamBattleArenaDeck?hiddenDeckIdx=3&cKey=only-hidden-team";
        var directory = TemporaryDirectory();
        var clock = new BattleClock(3);
        try
        {
            string token, key;
            JsonObject saved;
            await using (var server = new WarServer(directory, _ => 0, clock))
            using (var client = server.CreateClient())
            {
                (token, key) = await CreateAccountAsync(server, client);
                var stores = server.Services.GetRequiredService<IGameMasterStore>();
                var before = (await Send(client, token, key, "GetTeamBattleArenaInfo?"))["teamBattleArenaInfo"]!;
                Assert.Empty(before["deckInfo"]!.AsArray());
                await stores.ExecuteManagementAsync(1, "team-arena-unknown-field-fixture", (account, _) =>
                {
                    account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "teamBattleArena",
                        ValueJson = """{"future":9}""" });
                    return new GameMasterMutation<bool>(true, "");
                });
                saved = await Send(client, token, key, original);
                Assert.Equal(teams, Encoding.ASCII.GetString(Convert.FromBase64String((string)saved["deckSettingInfo"]!)));
                Assert.Equal(1, (int)saved["playData"]!["hiddenDeckIdx"]!);
                var onlyHidden = await Send(client, token, key, setHidden);
                Assert.Null(onlyHidden["deckSettingInfo"]);
                Assert.Equal(3, (int)onlyHidden["playData"]!["hiddenDeckIdx"]!);

                var administration = server.Services.GetRequiredService<AccountAdministration>();
                var otherId = await administration.CreateAsync("Different arena lineup");
                await administration.SelectAsync(otherId);
                var other = await administration.OpenSelectedGameSessionAsync();
                var otherInfo = (await Send(client, other.Binding.Token, other.PacketKey, "GetTeamBattleArenaInfo?"))["teamBattleArenaInfo"]!;
                Assert.Empty(otherInfo["deckInfo"]!.AsArray());
                Assert.Null(otherInfo["hiddenDeckIdx"]);
            }

            await using var restarted = new WarServer(directory, _ => 0, clock);
            using var resumed = restarted.CreateClient();
            Assert.True(JsonNode.DeepEquals(saved, await Send(resumed, token, key, original)));
            var projected = (await Send(resumed, token, key, "GetTeamBattleArenaInfo?"))["teamBattleArenaInfo"]!;
            Assert.Equal(5, projected["deckInfo"]!.AsArray().Count);
            Assert.Equal(new[] { 3, 1, 7 }, projected["deckInfo"]![0]!["heroList"]!.AsArray().Select(id => (int)id!));
            Assert.Equal(3, (int)projected["teamBuffPreset"]![2]!["presetNo"]!);
            Assert.Equal(3, (int)projected["hiddenDeckIdx"]!);
            var loggedIn = (await Send(resumed, token, key, "Login?"))["userTeamBattleArenaInfo"]!;
            Assert.True(JsonNode.DeepEquals(projected["deckInfo"], loggedIn["deckInfo"]));
            Assert.True(JsonNode.DeepEquals(projected["teamBuffPreset"], loggedIn["teamBuffPreset"]));
            Assert.Equal(3, (int)loggedIn["hiddenDeckIdx"]!);
            var store = restarted.Services.GetRequiredService<AccountAdministration>();
            var reopened = await store.LoadGameAccountAsync((await store.ResolveGameSessionAsync(token))!.Binding);
            Assert.Equal(9, (int)JsonNode.Parse(reopened!.Progress.Single(row => row.Name == "teamBattleArena").ValueJson)!["future"]!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        static string Encode(string text) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(text)));
    }
}
