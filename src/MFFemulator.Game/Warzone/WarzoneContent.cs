using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Warzone;

public sealed record WarzoneSeason(int Id, int Field, long StartsAt, long EndsAt, int RewardGroup, int? RankCalculationSeconds);
public sealed record WarzoneLeague(int Id, int Division, int StartsAt, int EndsAt);
public sealed record WarzoneFightReward(int Season, int EarnType, int Minimum, int Maximum, int PassPoints, WarReward Items);
public sealed record WarzonePassReward(int Group, int Step, bool Premium, WarReward Items);

public sealed record WarzoneContent(int UnlockStage, int StageId, int TokenId, int CardGroup, int PlacementCount,
    int DailyRewardCount, int RematchCount, int ScoreLimit, IReadOnlyList<WarzoneSeason> Seasons,
    IReadOnlyList<WarzoneLeague> Leagues, IReadOnlyList<WarzoneFightReward> Rewards,
    IReadOnlyList<WarzonePassReward> PassRewards, IReadOnlyDictionary<int, int> PassThresholds,
    IReadOnlyDictionary<int, int> RerollGold, int AutoClearTickets = 0)
{
    private const int TargetRegion = 1;

    public WarzoneSeason? SeasonAt(long now) => Seasons.SingleOrDefault(row => row.StartsAt <= now && now < row.EndsAt);
    public WarzoneSeason? LobbySeasonAt(long now) => SeasonAt(now) ?? Seasons.SingleOrDefault(row =>
        row.RankCalculationSeconds is { } delay && row.EndsAt <= now && now <= row.EndsAt + delay);
    public int LeagueAt(int score) => Leagues.Single(row => row.StartsAt <= score && score <= row.EndsAt).Id;

    public static WarzoneContent Load(string path, string sourceVersion, string bundleSha256)
    {
        using var file = File.OpenRead(path);
        using var decompressed = new GZipStream(file, CompressionMode.Decompress);
        var root = JsonNode.Parse(decompressed)!.AsObject();
        if ((int?)root["schemaVersion"] != 1 || (string?)root["sourceVersion"] != sourceVersion ||
            !string.Equals((string?)root["bundleSha256"], bundleSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Otherworld Battle rules do not match the active content.");

        var tables = root["tables"]!.AsObject();
        var closingWindows = root["observedRankCalculationSeconds"]!.AsObject();
        var regionalFields = tables["WARZONE"]!.AsArray().OfType<JsonObject>()
            .Where(row => Number(row, "IsOpen") > 0).ToDictionary(row => Number(row, "Order"), row => Number(row, "FieldId"));
        // Periods in current-region SyncData match these date strings at UTC+09.
        // Client data has upcoming passes beyond the defined field list.
        var seasons = tables["WARZONE_PASS"]!.AsArray().OfType<JsonObject>()
            .Where(row => Number(row, "Nation") == TargetRegion && regionalFields.ContainsKey(Number(row, "PassId")))
            .Select(row => new WarzoneSeason(Number(row, "PassId"), regionalFields[Number(row, "PassId")],
                Timestamp(row, "strStartDate"), Timestamp(row, "strEndDate"), Number(row, "RewardGroupId"),
                (int?)closingWindows[Number(row, "PassId").ToString(CultureInfo.InvariantCulture)]))
            .OrderBy(row => row.StartsAt).ToArray();
        var leagues = tables["WARZONE_LEAGUE"]!.AsArray().OfType<JsonObject>()
            .Select(row => new WarzoneLeague(Number(row, "LeagueId"), Number(row, "SubLeagueId"),
                Number(row, "BattleScoreStart"), Number(row, "BattleScoreEnd"))).ToArray();
        var configuration = tables["GAME_CONFIG"]!.AsObject();
        var rewards = tables["WARZONE_REWARD"]!.AsArray().OfType<JsonObject>()
            .Select(row => new WarzoneFightReward(Number(row, "Season"), Number(row, "Type"), Number(row, "ValueMin"),
                Number(row, "ValueMax"), Number(row, "PassPoint"), Reward(row))).ToArray();
        var pass = tables["WARZONE_PASS_REWARD"]!.AsArray().OfType<JsonObject>()
            .Select(row => new WarzonePassReward(Number(row, "RewardGroupId"), Number(row, "Step"),
                Number(row, "IsPremium") != 0, Reward(row))).ToArray();
        var thresholds = tables["WARZONE_PASS_STEP"]!.AsArray().OfType<JsonObject>()
            .ToDictionary(row => Number(row, "Step"), row => Number(row, "PassPoint"));
        // WarzonePriceData.ChangeEnemyUser = 1; PRICE_TYPE.GOLD = 2.
        var reroll = tables["WARZONE_PRICE"]!.AsArray().OfType<JsonObject>()
            .Where(row => Number(row, "Type") == 1 && Number(row, "PriceType") == 2)
            .ToDictionary(row => Number(row, "Times"), row => Number(row, "PriceQty"));
        return new(Number(configuration, "UNLOCK_WARZONE"), Number(configuration, "WARZONE_STAGE_ID"),
            Number(configuration, "WARZONE_TOKEN_ITEM_ID"), Number(root, "cardGroup"), Number(configuration, "WARZONE_PLACEMENT_COUNT"),
            Number(configuration, "WARZONE_REWARD_DAILY_MAX"), Number(configuration, "WARZONE_RESTART_MAX"),
            Number(configuration, "WARZONE_POINT_LIMIT"), seasons, leagues, rewards, pass, thresholds, reroll,
            (int?)root["autoClearTickets"] ?? 0);
    }

    private static WarReward Reward(JsonObject row) => new(Number(row, "RewardType"), Number(row, "RewardValue"), Number(row, "RewardQty"));
    private static int Number(JsonObject row, string name) => (int)row[name]!;

    private static long Timestamp(JsonObject row, string name)
    {
        var value = DateTime.ParseExact((string)row[name]!, "yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
        return new DateTimeOffset(value, TimeSpan.FromHours(9)).ToUnixTimeSeconds();
    }
}
