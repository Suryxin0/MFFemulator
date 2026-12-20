using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task LobbyAcknowledgementsAndImportedEpicProgressSurviveReloginAndRestart()
    {
        using var fixture = await Fixture.Create();
        long owner;
        long other;
        var epic = JsonNode.Parse("""{"isEnableEpicQuest":1,"eqList":[{"eqgi":1,"eqi":9999999,"isComplete":1,"eqv":"0"}]}""")!;
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            owner = session.Binding.AccountId;
            other = await accounts.CreateAsync("Other guide player");
            await accounts.ExecuteAsync(session.Binding, (account, _) =>
            {
                account.Progress.Add(new AccountProgress { Name = "eqInfo", ValueJson = epic.ToJsonString() });
                account.Progress.Add(new AccountProgress
                    { Name = AccountGuideService.TipPopupField, ValueJson = "[602]" });
                account.Progress.Add(new AccountProgress
                    { Name = AccountGuideService.TipRewardField, ValueJson = "[60201]" });
                return "seeded";
            });

            var growth = await Send(http, session, "PopUpGrowthMission?uID=1");
            Assert.Equal(1, (int)growth["desc"]![AccountGuideService.GrowthMissionField]!["popUpCount"]!);
            var tips = await Send(http, session, "GetGuideTipPopUp?tipID=603,604,603");
            Assert.Equal(new[] { 602, 603, 604 },
                tips["desc"]![AccountGuideService.TipPopupField]!.AsArray().Select(value => (int)value!));
            await Send(http, session, "GetGuideTipPopUp?tipID=603");
            await Send(http, session, "PopUpGrowthMission?uID=1");
        }

        await using (var restarted = fixture.Start())
        {
            using var http = restarted.CreateClient();
            var accounts = Admin(restarted);
            await accounts.SelectAsync(owner);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var login = (await Send(http, session, "Login?"))["desc"]!;
            var login2 = (await Send(http, session, "Login2?"))["desc"]!;
            Assert.Equal(1, (int)login[AccountGuideService.GrowthMissionField]!["popUpCount"]!);
            Assert.Equal(new[] { 602, 603, 604 },
                login2[AccountGuideService.TipPopupField]!.AsArray().Select(value => (int)value!));
            Assert.Equal(60201, (int)Assert.Single(login2[AccountGuideService.TipRewardField]!.AsArray())!);
            Assert.True(JsonNode.DeepEquals(epic, login["eqInfo"]));
            Assert.True(JsonNode.DeepEquals(epic, login2["eqInfo"]));
            var achievements = (await Send(http, session, "GetAchievementList?"))["desc"]!;
            Assert.True(JsonNode.DeepEquals(epic, achievements["eqInfo"]));

            await accounts.SelectAsync(other);
            var otherSession = await accounts.OpenSelectedGameSessionAsync();
            var otherLogin = (await Send(http, otherSession, "Login?"))["desc"]!;
            var otherLogin2 = (await Send(http, otherSession, "Login2?"))["desc"]!;
            Assert.Equal(0, (int)otherLogin[AccountGuideService.GrowthMissionField]!["popUpCount"]!);
            Assert.Empty(otherLogin2[AccountGuideService.TipPopupField]!.AsArray());
            Assert.Empty(otherLogin2["eqInfo"]!["eqList"]!.AsArray());
        }
    }
}
