namespace MFFemulator.Game.Accounts;

public static class GameCalendar
{
    public static long NextWeeklyReset(long now)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(now);
        var days = ((int)DayOfWeek.Friday - (int)time.DayOfWeek + 7) % 7;
        var reset = new DateTimeOffset(time.Date.AddDays(days).AddHours(1), TimeSpan.Zero);
        return (reset > time ? reset : reset.AddDays(7)).ToUnixTimeSeconds();
    }
}
