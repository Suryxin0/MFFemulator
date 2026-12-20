using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Story;

public readonly record struct BattleCost(long Energy, long BurningPoints)
{
    public void Spend(Account account)
    {
        if (Energy > 0) CurrencyChanges.Spend(account, "ge", Energy);
        if (BurningPoints > 0) CurrencyChanges.Spend(account, "gbp", BurningPoints);
    }
}

public sealed class BurningRules
{
    public BurningRecovery Recovery { get; }
    private readonly HashSet<int> stageTypes;
    private readonly Dictionary<(int Group, int Grade), float> discounts;

    internal BurningRules(JsonObject config, IEnumerable<JsonObject> grades)
    {
        Recovery = new((int)config["BURNING_MAX_REGEN_POINT"]!, (int)config["BURNING_REGEN_TIME"]!,
            (int)config["BURNING_REGEN_POINT"]!);
        stageTypes = config["BURNING_STAGE_TYPE"]!.AsArray().Select(x => (int)x!).ToHashSet();
        var rows = grades.ToArray();
        discounts = rows.ToDictionary(x => ((int)x["termBurningGroup"]!, (int)x["grade"]!),
            x => (float)x["discountEnergy"]!);
        if (Recovery.NaturalLimit <= 0 || Recovery.IntervalSeconds <= 0 || Recovery.PointsPerInterval <= 0 ||
            rows.Length != 4 || rows.Any(row => (int)row["termBurningGroup"]! is not (0 or 1) ||
                (int)row["grade"]! is not (1 or 2) || (float)row["discountEnergy"]! is < 0 or >= 1 ||
                (int)row["pointMin"]! != ((int)row["grade"]! == 1 ? 1 : Recovery.NaturalLimit + 1)))
            throw new InvalidDataException("Invalid BURNING_CONFIG or BURNING_POINT grades.");
    }

    public BattleCost Cost(Account account, WarStage stage, int count, long now)
    {
        var full = (long)stage.EnergyCost * count;
        var perClear = stage.BurningPoints;
        if (full == 0 || perClear <= 0 || !stageTypes.Contains(stage.Type)) return new(full, 0);
        var points = account.Balances.SingleOrDefault(x => x.Resource == "gbp")?.Amount ?? 0;
        if (points < perClear) return new(full, 0);
        var group = WarPaidEntitlement.OwnsAbility(account, 11004, now) ||
            WarPaidEntitlement.OwnsAbility(account, 11092, now) ? 1 : 0;
        // Match the clear-ticket popup: the grade at the start of each run
        // determines its discount, including the run that crosses the cap.
        var discounted = Math.Min(count, points / perClear);
        var boosted = points > Recovery.NaturalLimit
            ? Math.Min(discounted, 1 + (points - Recovery.NaturalLimit - 1) / perClear) : 0;
        var normal = discounted - boosted;
        var energy = boosted * Price(2) + normal * Price(1) + (count - discounted) * stage.EnergyCost;
        return new(energy, discounted * perClear);

        int Price(int grade) => (int)MathF.Ceiling(stage.EnergyCost - stage.EnergyCost * discounts[(group, grade)]);
    }
}
