using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Tests;

public sealed class ShieldProgressionTests
{
    [Fact]
    public void EarnedExperienceCarriesAcrossLevelsAndRefillsEnergyAtTheNewCap()
    {
        var shield = CreateProgression();
        var account = Player(level: 1, experience: 0, energy: 18, capacity: 42);

        Assert.Equal(new ShieldProgressionState(1, 1, 404), shield.Award(account, 404));
        Assert.Equal(18, Balance(account, "ge"));
        Assert.Equal(new ShieldProgressionState(1, 2, 15), shield.Award(account, 16));
        Assert.Equal(43, Balance(account, "gmaxE"));
        Assert.Equal(43, Balance(account, "ge"));
        Assert.Equal(new ShieldProgressionState(2, 4, 0), shield.Award(account, 1572));
        Assert.Equal(45, Balance(account, "gmaxE"));
        Assert.Equal(45, Balance(account, "ge"));
        var profile = JsonNode.Parse(account.Progress.Single().ValueJson)!;
        Assert.Equal(4, (int)profile["sLv"]!);
        Assert.Equal(0, (int)profile["sExp"]!);
        Assert.True((bool)profile["foreign"]!);
    }

    [Fact]
    public void ReachingTheActiveCapKeepsAboveCapacityEnergyAndDiscardsOnlyRemainingExperience()
    {
        var shield = CreateProgression();
        var account = Player(level: 69, experience: 432_880, energy: 125, capacity: 121);
        Assert.Equal(new ShieldProgressionState(69, 70, 0), shield.Award(account, 100));
        Assert.Equal(122, Balance(account, "gmaxE"));
        Assert.Equal(125, Balance(account, "ge"));
        var capped = account.Progress.Single().ValueJson;
        Assert.Equal(new ShieldProgressionState(70, 70, 0), shield.Award(account, int.MaxValue));
        Assert.Equal(capped, account.Progress.Single().ValueJson);
        Assert.Equal(125, Balance(account, "ge"));
    }

    private static ShieldProgression CreateProgression() => new(ShieldLevelContent.Load(Path.Combine(
        AppContext.BaseDirectory, "content", "12.4.1", "shield-level-content.json"), "12.4.1",
        "623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7"));

    private static Account Player(int level, int experience, long energy, long capacity) => new()
    {
        Label = "S.H.I.E.L.D. level fixture",
        TemplateId = "fixture",
        Progress = [new() { Name = "accountInfo", ValueJson =
            new JsonObject { ["sLv"] = level, ["sExp"] = experience, ["foreign"] = true }.ToJsonString() }],
        Balances = [new() { Resource = "ge", Amount = energy }, new() { Resource = "gmaxE", Amount = capacity }],
    };

    private static long Balance(Account account, string resource) => account.Balances.Single(row => row.Resource == resource).Amount;
}
