using MFFemulator.Game.WorldEvent;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Fact]
    public async Task WorldEventLoginProjectsTheCurrentOrNextWindowThroughTheWeeklyBoundary()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-19T08:29:59Z"));
        await using var server = fixture.Start(clock);
        using var client = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var schedule = server.Services.GetRequiredService<WorldEventSchedule>();

        await CheckWindow(10703, "2026-12-19T03:00:00Z", "2026-12-19T08:30:00Z");
        clock.Now = clock.Now.AddSeconds(1);
        await CheckWindow(10704, "2026-12-19T09:00:00Z", "2026-12-19T14:30:00Z");
        clock.Now = DateTimeOffset.Parse("2026-12-19T14:30:00Z");
        await CheckWindow(10101, "2026-12-19T15:00:00Z", "2026-12-19T20:30:00Z");
        clock.Now = DateTimeOffset.Parse("2026-12-19T18:49:27Z");
        await CheckWindow(10101, "2026-12-19T15:00:00Z", "2026-12-19T20:30:00Z");

        async Task CheckWindow(int id, string startsAt, string endsAt)
        {
            var slot = schedule.CurrentOrNext(clock.Now.ToUnixTimeSeconds());
            Assert.Equal(id, slot.Id);
            Assert.Equal(430101, slot.StageId);
            Assert.Equal(id, slot.RewardGroup);
            Assert.Equal(DateTimeOffset.Parse(startsAt).ToUnixTimeSeconds(), slot.StartsAt);
            Assert.Equal(DateTimeOffset.Parse(endsAt).ToUnixTimeSeconds(), slot.EndsAt);

            var desc = (await Send(client, session, "Login"))["desc"]!;
            Assert.Equal(id, (int)desc["worldEventId"]!);
            Assert.Equal(1, (int)desc["worldEventOpenYN"]!);
            Assert.Equal(2, (int)desc["maxEnterCount"]!);
            Assert.Equal("", (string)desc["enterEventIds"]!);
        }
    }
}
