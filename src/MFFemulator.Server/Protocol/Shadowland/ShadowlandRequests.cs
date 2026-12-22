using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Shadowland;
using MFFemulator.Game.Story;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class ShadowlandRequests(ShadowlandService gameplay)
{
    public JsonObject Info(Account account, long now)
    {
        var view = gameplay.View(account, now);
        var data = new JsonObject { ["ugi"] = CurrencyChanges.Project(account) };
        ProjectProgress(data, view);
        data["sfil"] = ProjectFloors(view);
        if (gameplay.InfiniteEnabled) data["infiniteOn"] = true;
        data["suhl"] = Numbers(view.UsedHeroes);
        data["srhl"] = Numbers(view.ResetHeroes);
        data["src"] = view.ResetCount;
        data["prevInfo"] = new JsonArray(view.PreviousWins.Select(win => new JsonObject
        {
            ["floor"] = win.Floor, ["ssi"] = win.Step, ["stageID"] = win.Stage, ["hIDs"] = string.Join(',', win.Heroes),
        }).ToArray());
        return Reply(now, data);
    }

    public JsonObject? Stage(Account account, int floor, long now)
    {
        var view = gameplay.View(account, now);
        var win = view.Wins.SingleOrDefault(win => win.Floor == floor);
        if (gameplay.RegularFloor(floor) is null && win is null && view.Offer?.Floor != floor) return null;
        return Reply(now, new JsonObject
        {
            ["slcf"] = view.LastFloor,
            ["sfil"] = new JsonArray(FloorRow(floor, win, view.Offer?.Floor == floor ? view.Offer : null)),
        });
    }

    public Task<JsonObject?> StageAsync(AccountSession session, Account account, int floor, long now, CancellationToken token) =>
        Stage(account, floor, now) is { } result ? Task.FromResult<JsonObject?>(result) :
            gameplay.OfferAsync(session, floor, false, null, Offered, token);

    public void ProjectAccount(Account account, JsonObject data, long now)
    {
        var view = gameplay.View(account, now);
        ProjectProgress(data, view);
        data["suhl"] = Numbers(view.UsedHeroes);
    }

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
        if (operation == "ChangeShadowLandInfiniteStage")
            return Number(fields, "floor", out var offeredFloor)
                ? gameplay.OfferAsync(session, offeredFloor, true, fingerprint, Offered, token)
                : Task.FromResult<JsonObject?>(null);
        if (operation == "ResetHeroShadowLand")
            return ParseHeroes(fields.GetValueOrDefault("heroIDList")) is { } requested
                ? gameplay.ResetHeroesAsync(session, requested, fingerprint, Reset, token)
                : Task.FromResult<JsonObject?>(null);
        if (operation == "SkipShadowLand")
        {
            if (!Number(fields, "startFloor", out var start) || !Number(fields, "endFloor", out var end) ||
                !TicketSerial(fields, out var skipTicket)) return Task.FromResult<JsonObject?>(null);
            return gameplay.SkipAsync(session, start, end, skipTicket, fingerprint, Skipped, token);
        }
        var mode = operation switch
        {
            "StartShadowLand" or "FinishShadowLand" => ShadowlandMode.Regular,
            "StartShadowLandChallenge" or "FinishShadowLandChallenge" => ShadowlandMode.Challenge,
            "StartShadowLandInfinite" or "FinishShadowLandInfinite" => ShadowlandMode.Infinite,
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        if (operation.StartsWith("Start", StringComparison.Ordinal))
        {
            if (!Number(fields, "floor", out var floor) || !Number(fields, "stageID", out var stage) ||
                ParseHeroes(fields.GetValueOrDefault(mode == ShadowlandMode.Challenge ? "heroList" : "heroIDList")) is not { } heroes)
                return Task.FromResult<JsonObject?>(null);
            Number(fields, "step", out var step);
            Number(fields, "autoRunCount", out var autoOrder);
            TicketSerial(fields, out var ticket);
            return gameplay.StartAsync(session, new(mode, floor, stage, step, heroes, autoOrder, ticket), fingerprint, Started, token);
        }
        if (!fields.TryGetValue("gameKey", out var gameKey) || !fields.TryGetValue("finishType", out var result))
            return Task.FromResult<JsonObject?>(null);
        Number(fields, "aliveHero", out var alive);
        return gameplay.FinishAsync(session, mode, Number(fields, "floor", out var finishFloor) ? finishFloor : null,
            Number(fields, "stageID", out var finishStage) ? finishStage : null,
            Number(fields, "step", out var finishStep) ? finishStep : null,
            gameKey, IsSet(result), alive, Finished, token);
    }

    private static JsonObject Started(Account account, ShadowlandStarted result, long now) => Reply(now, new JsonObject
    {
        ["gameKey"] = result.GameKey, ["stageID"] = result.Stage, ["floor"] = result.Floor,
        ["ugi"] = CurrencyChanges.Project(account),
    });

    private static JsonObject Finished(Account account, ShadowlandFinished result, long now)
    {
        var desc = new JsonObject
        {
            ["ugi"] = CurrencyChanges.Project(account),
            ["updateItemList"] = new JsonArray(result.Items.Select(InventoryChanges.ProjectItem).ToArray()),
            ["attachedItemList"] = RewardRows(result.Rewards),
            ["isSendMail"] = result.MailCount,
        };
        if (result.MailCount > 0) desc["unreadMailCount"] = MailboxService.Count(account, now);
        if (result.Mode == ShadowlandMode.Challenge)
        {
            desc["clearFloor"] = result.View.ChallengeFloor;
            return Reply(now, desc);
        }
        desc["slcf"] = result.View.LastFloor;
        desc["suhl"] = Numbers(result.View.UsedHeroes);
        StageCollectionRequests.WriteDrop(desc, result.Collection);
        if (result.FuturePassPoints > 0) desc["addFuturePassPoint"] = result.FuturePassPoints;
        if (result.QuestReward is { } quest) desc["qr"] = RewardRows([quest])[0]!.DeepClone();
        if (result.Ticket is { } ticket) desc["clearTicket"] = new JsonObject
        { ["isn"] = ticket.InstanceId, ["qty"] = ticket.Quantity };
        if (result.Mode == ShadowlandMode.Infinite)
        {
            desc["aliveHero"] = result.AliveHeroes;
            desc["fr"] = RewardRows(result.FirstRewards);
            if (result.Tokens is not null) desc["tokenReward"] = RewardRows([result.Tokens])[0]!.DeepClone();
            if (result.ExtraTokens > 0) desc["specialTokenRewardQty"] = result.ExtraTokens;
        }
        else if (result.FirstRewards.Count > 0) desc["fr"] = RewardRows(result.FirstRewards)[0]!.DeepClone();
        return Reply(now, desc);
    }

    private JsonObject Skipped(Account account, ShadowlandSkipped result, long now)
    {
        var desc = new JsonObject
        {
            ["ugi"] = CurrencyChanges.Project(account), ["slcf"] = result.View.LastFloor,
            ["startFloor"] = result.Start, ["endFloor"] = result.RequestedEnd, ["lastSkipFloor"] = result.View.LastFloor,
            ["suhl"] = Numbers(result.View.UsedHeroes),
            ["clearTicket"] = new JsonObject { ["isn"] = result.Ticket.InstanceId, ["qty"] = result.Ticket.Quantity },
            ["updateItemList"] = new JsonArray(result.Items.Select(InventoryChanges.ProjectItem).ToArray()),
            ["clearFloorInfo"] = new JsonArray(result.Floors.Select(SweptFloor).ToArray()),
            ["sfil"] = ProjectFloors(result.View),
        };
        return Reply(now, desc);
    }

    private static JsonObject SweptFloor(ShadowlandSkipRow floor)
    {
        var data = new JsonObject
        {
            ["floor"] = floor.Floor, ["attachedItemList"] = RewardRows(floor.Rewards), ["isSendMail"] = floor.MailCount,
        };
        if (floor.QuestReward is { } quest) data["qr"] = RewardRows([quest])[0]!.DeepClone();
        StageCollectionRequests.WriteDrop(data, floor.Collection);
        return data;
    }

    private static JsonObject Reset(Account account, ShadowlandView view, long now) => Reply(now, new JsonObject
    {
        ["suhl"] = Numbers(view.UsedHeroes), ["srhl"] = Numbers(view.ResetHeroes), ["src"] = view.ResetCount,
        ["ugi"] = CurrencyChanges.Project(account),
    });

    private JsonObject Offered(Account account, ShadowlandView view, ShadowlandOffer offer, long now)
    {
        var desc = new JsonObject
        {
            ["sfil"] = new JsonArray(FloorRow(offer.Floor, null, offer)), ["suhl"] = Numbers(view.UsedHeroes),
            ["ugi"] = CurrencyChanges.Project(account),
        };
        ProjectProgress(desc, view);
        return Reply(now, desc);
    }

    private static void ProjectProgress(JsonObject desc, ShadowlandView view)
    {
        desc["nwrt"] = view.Reset;
        desc["slcf"] = view.LastFloor;
        desc["slhfc"] = view.Best;
        desc["slplfc"] = view.PreviousFloor;
        desc["challengeFloor"] = view.ChallengeFloor;
    }

    private JsonArray ProjectFloors(ShadowlandView view)
    {
        var rows = new JsonArray(view.Wins.Select(win => FloorRow(win.Floor, win)).ToArray());
        if (view.Offer is { } offer) rows.Add(FloorRow(offer.Floor, null, offer));
        return rows;
    }

    private JsonObject FloorRow(int floor, ShadowlandWin? win, ShadowlandOffer? offer = null) => new()
    {
        ["floor"] = floor,
        ["pi"] = new JsonObject
        {
            ["sil"] = Numbers(gameplay.RegularFloor(floor)?.Stages.Select(row => row.Step) ?? []),
            ["isClear"] = win is not null, ["ssi"] = win?.Step ?? 0, ["stageID"] = win?.Stage ?? offer?.Stage ?? 0,
            ["changeCnt"] = offer?.Changes ?? 0,
        },
    };

    private static JsonArray Numbers(IEnumerable<int> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

    private static bool TicketSerial(IReadOnlyDictionary<string, string> fields, out long serial) =>
        long.TryParse(fields.GetValueOrDefault("autoRunClearTicketISN"), NumberStyles.None, CultureInfo.InvariantCulture, out serial);

    private static int[]? ParseHeroes(string? encoded)
    {
        if (string.IsNullOrEmpty(encoded)) return null;
        string text;
        try { text = Encoding.ASCII.GetString(Convert.FromBase64String(encoded.Replace(' ', '+'))); }
        catch (FormatException) { return null; }
        var heroes = new List<int>();
        foreach (var entry in text.Split(','))
        {
            if (!int.TryParse(entry, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return null;
            if (id > 0) heroes.Add(id);
        }
        return heroes.ToArray();
    }
}
