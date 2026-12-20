using System.Text.Json.Nodes;

namespace MFFemulator.Game.Accounts;

// GAME_CONFIG.ENERGY_COOLTIME. The saved deadline is independent of legacy
// ugi.geCTime, which older servers also wrote as the time of a spend.
public static class EnergyRecovery
{
    public const int IntervalSeconds = 300;
    private const string State = "energyRecovery";

    public static void Settle(Account account, long now)
    {
        var energy = account.Balances.SingleOrDefault(x => x.Resource == "ge");
        var max = account.Balances.SingleOrDefault(x => x.Resource == "gmaxE");
        if (energy is null || max is not { Amount: > 0 }) return;
        account.EnergyClock = now;
        var state = AccountProgressFragments.Read(account, State)?.AsObject();
        var next = (long?)state?["next"] ?? 0;
        if (energy.Amount >= max.Amount)
        {
            if (next > 0) Save(account, state!, 0);
            return;
        }
        if (next <= 0) next = checked(now + IntervalSeconds);
        else if (next <= now)
        {
            var ticks = (now - next) / IntervalSeconds + 1;
            energy.Amount = Math.Min(max.Amount, checked(energy.Amount + ticks));
            next = energy.Amount == max.Amount ? 0 : checked(next + ticks * IntervalSeconds);
        }
        Save(account, state ?? new JsonObject(), next);
    }

    internal static void BalanceChanged(Account account)
    {
        if (account.EnergyClock is { } now) Settle(account, now);
    }

    internal static void Project(Account account, JsonObject ugi)
    {
        if (account.EnergyClock is not { } now) return;
        var next = (long?)AccountProgressFragments.Read(account, State)?["next"];
        ugi["geCTime"] = next is > 0 ? next.Value : checked(now + IntervalSeconds);
    }

    private static void Save(Account account, JsonObject state, long next)
    {
        if ((long?)state["next"] == next) return;
        state["next"] = next;
        AccountProgressFragments.Save(account, State, state);
    }
}
