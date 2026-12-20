using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Alliance;

namespace MFFemulator.Game.Accounts;

public sealed record ShieldLevelRule(int ShieldLevel, int Exp, int MaxKey, int UnlockArmorySlot,
    int UnlockTeamGroup, int AntimatterMax, int UnlockUruSlotNo);

public sealed record ShieldLevelContent(string SourceVersion, string BundleSha256, int FormatRevision,
    int MaximumLevel, ShieldLevelRule[] Levels)
{
    public static ShieldLevelContent Load(string path, string sourceVersion, string bundleSha256)
    {
        var content = JsonSerializer.Deserialize<ShieldLevelContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (content is null || content.FormatRevision != 1 || content.SourceVersion != sourceVersion ||
            !string.Equals(content.BundleSha256, bundleSha256, StringComparison.OrdinalIgnoreCase) ||
            content.Levels is not { Length: > 0 } || content.MaximumLevel <= 1 || content.MaximumLevel > content.Levels.Length ||
            content.Levels.Where((row, index) => row.ShieldLevel != index + 1).Any() ||
            content.Levels.Any(row => row.Exp <= 0 || row.MaxKey <= 0))
            throw new InvalidDataException("S.H.I.E.L.D. level rules do not match the active content.");
        return content;
    }
}

public sealed record ShieldProgressionState(int PreviousLevel, int Level, int Experience);
public sealed record ShieldBattleExperience(int Level, int Experience, int Added);

public sealed class ShieldProgression(ShieldLevelContent content)
{
    public const int RewardType = 999;

    public ShieldBattleExperience? AwardBattle(Account account, long spentEnergy, long now)
    {
        if (spentEnergy <= 0) return null;
        var profile = AccountProgressFragments.Read(account, "accountInfo");
        if ((int?)profile?["sLv"] is not (> 0 and var level) || (int?)profile["sExp"] is not >= 0) return null;
        if (level >= content.MaximumLevel) return new(level, (int)profile["sExp"]!, 0);
        var added = checked((int)AllianceExperienceTerm.AddBattleBonus(account, checked(10 * spentEnergy), now, shield: true));
        var result = Award(account, added);
        return new(result.Level, result.Experience, added);
    }

    public ShieldProgressionState Award(Account account, int amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        var profile = AccountProgressFragments.Read(account, "accountInfo") as JsonObject;
        if (profile?["sLv"] is not JsonValue levelValue || !levelValue.TryGetValue<int>(out var level) || level <= 0 ||
            profile["sExp"] is not JsonValue experienceValue || !experienceValue.TryGetValue<int>(out var experience) || experience < 0)
            throw new InvalidDataException("S.H.I.E.L.D. reward requires a stored level and experience.");
        if (level >= content.MaximumLevel) return new(level, level, experience);

        var previousLevel = level;
        var remaining = (long)experience + amount;
        while (level < content.MaximumLevel && remaining >= content.Levels[level - 1].Exp)
        {
            remaining -= content.Levels[level - 1].Exp;
            level++;
        }
        experience = level == content.MaximumLevel ? 0 : (int)remaining;
        if (level != previousLevel)
        {
            // Raise the base cap by the table delta, preserving other capacity bonuses.
            var capacity = content.Levels[level - 1].MaxKey - content.Levels[previousLevel - 1].MaxKey;
            var maximumEnergy = CurrencyChanges.Add(account, "gmaxE", capacity);
            var energy = account.Balances.Single(row => row.Resource == "ge").Amount;
            if (energy < maximumEnergy) CurrencyChanges.Add(account, "ge", maximumEnergy - energy);
        }
        profile["sLv"] = level;
        profile["sExp"] = experience;
        AccountProgressFragments.Save(account, "accountInfo", profile);
        return new(previousLevel, level, experience);
    }
}
