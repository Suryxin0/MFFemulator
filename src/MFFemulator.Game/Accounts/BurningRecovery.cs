using System.Text.Json.Nodes;

namespace MFFemulator.Game.Accounts;

// gbplrt is the start of the current interval, unlike the energy deadline.
// Never catch up from a timestamp copied from a legacy account template.
public sealed record BurningRecovery(int NaturalLimit, int IntervalSeconds, int PointsPerInterval)
{
    public const string State = "burningRecovery";

    public void Settle(Account account, long now)
    {
        var balance = account.Balances.SingleOrDefault(x => x.Resource == "gbp");
        if (balance is null) return;
        account.BurningClock = (this, now);
        var state = AccountProgressFragments.Read(account, State)?.AsObject();
        var last = (long?)state?["last"] ?? 0;
        if (balance.Amount < NaturalLimit)
        {
            if (last <= 0 || last > now) last = now;
            var ticks = (now - last) / IntervalSeconds;
            if (ticks > 0)
            {
                balance.Amount = Math.Min(NaturalLimit, checked(balance.Amount + ticks * PointsPerInterval));
                last += ticks * IntervalSeconds;
            }
        }
        if (balance.Amount >= NaturalLimit) last = 0;
        if (((long?)state?["last"] ?? 0) == last) return;
        state ??= new JsonObject();
        state["last"] = last;
        AccountProgressFragments.Save(account, State, state);
    }

    internal static void Project(Account account, JsonObject ugi)
    {
        if (account.BurningClock is not { } clock) return;
        var last = (long?)AccountProgressFragments.Read(account, State)?["last"];
        ugi["gbplrt"] = last is > 0 ? last.Value : clock.Now;
    }
}
