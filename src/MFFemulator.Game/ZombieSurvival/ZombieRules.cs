using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.ZombieSurvival;

public sealed record ZombieDifficulty(int Step, int Stage, int Normal, int Large, int Elite, int Survivors, int Base);
public sealed record ZombieObjective(int Id, int Category, int Kind, int Parameter, int Target, WarReward[] Rewards);
public sealed record ZombieRankPrize(int Id, int Minimum, int Maximum, WarReward[] Rewards);
public sealed record ZombieUpgrade(int Type, int Id);
public sealed record ZombieSeason(long Key, int Id, long NextSchedule, long NextOpening, bool Playing, int Rotation)
{
    private static readonly TimeSpan GameOffset = TimeSpan.FromHours(9);

    public static ZombieSeason At(long now)
    {
        var local = DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(GameOffset);
        var sunday = new DateTimeOffset(local.Date.AddDays(-(int)local.DayOfWeek), GameOffset);
        var playing = local >= sunday.AddMinutes(30);
        if (!playing) sunday = sunday.AddDays(-7);
        var start = sunday.ToUnixTimeSeconds();
        var rotation = (int)((start - new DateTimeOffset(2026, 9, 13, 0, 0, 0, GameOffset).ToUnixTimeSeconds()) / 604800);
        var id = ISOWeek.GetYear(sunday.Date) * 100 + ISOWeek.GetWeekOfYear(sunday.Date);
        return new(start, id, sunday.AddDays(7).ToUnixTimeSeconds(), sunday.AddDays(7).AddMinutes(30).ToUnixTimeSeconds(), playing, rotation);
    }
}

public sealed record ZombieRules(int UnlockStage, int AutoTickets, IReadOnlyDictionary<int, ZombieDifficulty> Difficulties,
    int[] SkillLocks, IReadOnlyDictionary<int, ZombieUpgrade[]> Upgrades, ZombieObjective[] Objectives, ZombieRankPrize[] Prizes)
{
    public static ZombieRules Load(string path, ItemIndexContent items)
    {
        using var file = File.OpenRead(path);
        using var source = new GZipStream(file, CompressionMode.Decompress);
        using var document = JsonDocument.Parse(source);
        var data = document.RootElement;
        if (Number(data, "schemaVersion") != 1 || data.GetProperty("sourceVersion").GetString() != items.ClientVersion ||
            !string.Equals(data.GetProperty("bundleSha256").GetString(), items.Source.BundleSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{path}: Zombie Survival content differs from the active item index.");
        var mode = data.GetProperty("zombieSurvival");
        JsonElement.ArrayEnumerator Rows(string key) => mode.GetProperty(key).EnumerateArray();
        var difficulties = Rows("ZOMBIE_SURVIVAL").Select(row => new ZombieDifficulty(Number(row, "zombieId"),
            Number(row, "stageId"), Number(row, "killPoint1"), Number(row, "killPoint2"), Number(row, "killPoint3"),
            Number(row, "survivalPoint"), Number(row, "defaultPoint"))).ToDictionary(row => row.Step);
        var locks = Rows("ZOMBIE_SURVIVAL_SKILL_LOCK").Select(row => Number(row, "lockId")).Order().ToArray();
        var upgrades = Rows("ZOMBIE_SURVIVAL_UPGRADE").Select(row => new ZombieUpgrade(Number(row, "upgradeType"), Number(row, "upgradeId")))
            .GroupBy(row => row.Type).ToDictionary(group => group.Key, group => group.OrderBy(row => row.Id).ToArray());
        var objectives = Rows("ACHIEVEMENTS").Select(row => new ZombieObjective(Number(row, "id"), Number(row, "categoryId"),
            Number(row, "acheieveType"), Number(row, "value1"), Number(row, "complete"), Rewards(row, ["1", "2"])))
            .OrderBy(row => row.Id).ToArray();
        var prizes = Rows("ZOMBIE_SURVIVAL_RANK_REWARD").Select(row => new ZombieRankPrize(Number(row, "rewardId"),
            Number(row, "rewardRankMin"), Number(row, "rewardRankMax"), Rewards(row, ["", "2", "3"]))).ToArray();
        if (difficulties.Count == 0 || locks.Length == 0 || upgrades.Count == 0 || objectives.Length == 0 || prizes.Length == 0 ||
            objectives.Any(row => row.Target <= 0 || row.Kind is not (20 or 256 or 257) || row.Kind == 256 && row.Parameter is < 1 or > 3))
            throw new InvalidDataException($"{path}: incomplete or unsupported Zombie Survival rule definitions.");
        var config = data.GetProperty("config");
        return new(Number(config, "ZOMBIE_UNLOCK_STAGE"), Number(config, "AUTO_ZOMBIE_CLEAR_TICKETS"),
            difficulties, locks, upgrades, objectives, prizes);
    }

    public int SkillLock(ZombieSeason season) => SkillLocks[RotationIndex(season.Rotation, SkillLocks.Length)];

    public ZombieUpgrade[] SeasonUpgrades(ZombieSeason season) => Upgrades.OrderBy(group => group.Key)
        .Select(group => group.Value[RotationIndex(season.Rotation + (group.Key == 1 ? 1 : 0), group.Value.Length)]).ToArray();

    private static int RotationIndex(int rotation, int length) => (rotation % length + length) % length;
    private static int Number(JsonElement row, string field) => row.GetProperty(field).GetInt32();

    private static WarReward[] Rewards(JsonElement row, string[] suffixes) => suffixes.Select(suffix =>
        new WarReward(Number(row, "rewardType" + suffix), Number(row, "rewardValue" + suffix), Number(row, "rewardQty" + suffix)))
        .Where(reward => reward.Type > 0 && reward.Quantity > 0).ToArray();
}

public sealed class ZombieStanding
{
    public long Season { get; set; }
    public long AccountId { get; set; }
    public int Generation { get; set; }
    public int Score { get; set; }
    public int ScoreStep { get; set; }
    public int TopStep { get; set; }
    public long ScoredAt { get; set; }
    public int Kills { get; set; }
    public int Clears { get; set; }
    public int ClearsAtLeastTwo { get; set; }
    public int ClearsAtLeastThree { get; set; }
    public string Claimed { get; set; } = "[]";
    public string Team { get; set; } = "[]";
    public string Nickname { get; set; } = "";
    public long Representative { get; set; }
    public bool RankRewardSettled { get; set; }
}

public interface IZombieStandings
{
    Task<ZombieStanding[]> ReadSeasonAsync(long season, CancellationToken token);
    Task<ZombieStanding[]> ReadAccountAsync(CancellationToken token);
    Task<ZombieStanding[]> ReadAccountAsync(long accountId, int generation, CancellationToken token);
    Task<IReadOnlyDictionary<long, ZombieRankProfile>> ReadProfilesAsync(long[] accountIds, CancellationToken token);
    void Add(ZombieStanding standing);
}

public interface IZombieAccountStore
{
    Task<T?> ExecuteZombieAsync<T>(AccountSession session,
        Func<Account, IStoryRunStore, IHeroGrowthReceiptStore, IZombieStandings, long, CancellationToken, Task<T?>> run,
        CancellationToken token) where T : class;
}
