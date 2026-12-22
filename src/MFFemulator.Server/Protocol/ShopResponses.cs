using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Server.Protocol;

public sealed class ShopResponses(ShopCatalog catalog, ShopService shop, StartupResponses startup, ShopRedemptionContent points)
{
    private readonly int firstPurchaseEvent = (int)startup.Copy("Login", 0)["desc"]!["events"]!.AsArray()
        .Single(x => (int?)x?["eventType"] == 47)!["eventNo"]!;
    public int MileageGroup { get; } = (int)startup.Copy("Login2", 0)["desc"]!["mCG"]!;

    public JsonObject Catalogue(Account account, long now, string? clientVersion)
    {
        var desc = catalog.Catalogue(clientVersion);
        WriteEpicGoods(desc);
        WriteRelay(desc, account);
        WriteLoyalty(desc, account);
        desc["emblemToDataGoodsID"] = new JsonArray(catalog.Offers.Values
            .Where(x => !catalog.HiddenGoods.Contains(x.Id) &&
                x.Candidates?.Any(candidate => catalog.EmblemIds.Contains(candidate.Value)) == true)
            .Select(x => (JsonNode)JsonValue.Create(x.Id)!).ToArray());
        WriteCounts(desc, account, now);
        WriteMileage(desc, account, now);
        WriteFirstPurchase(desc, account);
        return Reply(now, desc);
    }

    public static JsonObject Rotation(long now) =>
        Reply(now, new JsonObject { ["rotationGoodsList"] = new JsonArray() });

    public static JsonObject WarzoneGoods(Account account, long now)
    {
        var desc = new JsonObject { ["ugi"] = CurrencyChanges.Project(account), ["warZoneShopBuffList"] = new JsonArray() };
        // Items use the common catalog. A loaded battle state can refresh the
        // scene, while the shop entry alone does not create a season or record.
        if (account.Progress.SingleOrDefault(x => x.Name == "wzInfo") is { } warzone)
            desc["wzInfo"] = JsonNode.Parse(warzone.ValueJson);
        return Reply(now, desc);
    }

    public void WriteCounts(JsonObject desc, Account account, long now) => WriteCounts(desc, shop.Counts(account, now));

    public static void WriteRelay(JsonObject desc, Account account)
    {
        var steps = ShopRelayStep.Read(account);
        if (steps.Count > 0) desc["rgl"] = steps;
    }

    public static void WriteLoyalty(JsonObject desc, Account account)
    {
        var counts = ShopLoyalty.Read(account);
        if (counts.Count > 0) desc["pAd"] = counts;
    }

    public void WriteEpicGoods(JsonObject desc) => desc["eqGoodsList"] = points.EpicGoods(
        startup.Copy("Login2", 0)["desc"]!["eqGoodsList"] as JsonArray);

    public void WriteMileage(JsonObject desc, Account account, long now)
    {
        var mileage = PaidShopProgress.Mileage(account, now);
        desc["mC"] = mileage.Points;
        desc["nmRT"] = mileage.ResetsAt;
        desc["mCG"] = MileageGroup;
    }

    public void WriteFirstPurchase(JsonObject desc, Account account)
    {
        var count = !PaidShopProgress.HasFirstPurchase(account) ? -1 :
            PaidShopProgress.HasClaimedFirstPurchase(account) ? 1 : 0;
        desc["firstPurchaseInfo"] = new JsonObject { ["eventNo"] = firstPurchaseEvent, ["rewardCount"] = count };
    }

    public Task<JsonObject?> ClaimFirstPurchaseAsync(AccountSession session, CancellationToken cancellationToken) =>
        shop.ClaimFirstPurchaseAsync(session, (account, reward, now) =>
        {
            var desc = new JsonObject
            {
                ["rewardItem"] = new JsonObject { ["type"] = reward.Type, ["value"] = reward.Value, ["qty"] = reward.Quantity },
                ["unreadMailCount"] = MailboxService.Count(account, now),
            };
            WriteFirstPurchase(desc, account);
            return Reply(now, desc);
        }, cancellationToken);

    public Task<JsonObject?> ClaimTermRewardAsync(AccountSession session, IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        var ability = parameters.GetValueOrDefault("abilityID");
        if (string.IsNullOrEmpty(ability) || string.IsNullOrEmpty(parameters.GetValueOrDefault("cKey")))
            return Task.FromResult<JsonObject?>(null);
        if (!Number(parameters, "abilityID", out _))
        {
            try { ability = Encoding.UTF8.GetString(Convert.FromBase64String(ability)); }
            catch (FormatException) { return Task.FromResult<JsonObject?>(null); }
        }
        var abilities = new List<int>();
        foreach (var value in ability.Split(','))
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                return Task.FromResult<JsonObject?>(null);
            if (!abilities.Contains(id)) abilities.Add(id);
        }
        int? choice = Number(parameters, "pickID", out var pick) && pick != 0 ? pick : null;
        return shop.ClaimTermRewardAsync(session, MutationFingerprint.For(parameters), abilities, choice,
            (account, rewards, items, now) => Reply(now, new JsonObject
            {
                ["attachList"] = new JsonArray(rewards.Select(x => (JsonNode?)new JsonObject
                    { ["type"] = x.Type, ["value"] = x.Value, ["qty"] = x.Quantity }).ToArray()),
                ["updateItemList"] = new JsonArray(items.Select(x => (JsonNode?)InventoryChanges.ProjectItem(x)).ToArray()),
                ["termServiceList"] = WarPaidEntitlement.TermServices(account),
                ["ugi"] = CurrencyChanges.Project(account),
            }), cancellationToken);
    }

    public Task<JsonObject?> BuyAsync(AccountSession session, IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        if (!Number(parameters, "goodsID", out var id) || string.IsNullOrEmpty(parameters.GetValueOrDefault("cKey")))
            return Task.FromResult<JsonObject?>(null);
        var quantity = 1;
        var countField = parameters.ContainsKey("fpPurchseQty") ? "fpPurchseQty" : "purchseQty";
        if (parameters.ContainsKey(countField) && !Number(parameters, countField, out quantity))
            return Task.FromResult<JsonObject?>(null);
        int? selection = null;
        if (parameters.TryGetValue("pickItemID", out var pick) && pick is not ("-1" or "0"))
        {
            if (!Number(parameters, "pickItemID", out var value)) return Task.FromResult<JsonObject?>(null);
            selection = value;
        }
        if (parameters.ContainsKey("fpPurchseQty") && parameters.ContainsKey("purchseQty"))
            return Task.FromResult<JsonObject?>(null);
        int? loyalty = Number(parameters, "pAdID", out var advantage) && advantage > 0 ? advantage : null;
        var free = parameters.GetValueOrDefault("freePurchase") == "1";
        return shop.ExecuteAsync(session, MutationFingerprint.For(parameters), new(id, quantity, selection, free, loyalty), MileageGroup,
            Purchase, cancellationToken);
    }

    private JsonObject Purchase(Account account, ShopPurchaseResult result, long now)
    {
        var wallet = CurrencyChanges.Project(account);
        var profile = JsonNode.Parse(account.Progress.Single(x => x.Name == "accountInfo").ValueJson)!;
        var desc = new JsonObject
        {
            ["boughtGoodsID"] = result.Goods,
            ["purchaseCount"] = result.Purchased,
            [UniformService.FirstPurchaseField] = UniformService.FirstPriceEligible(account) ? 1 : 0,
            ["isSendMail"] = result.SelectionDeferred || result.ProductMailed ? 1 : 0,
            ["bonusGoodsYN"] = result.BonusMailed ? 1 : 0,
            ["unreadMailCount"] = MailboxService.Count(account, now),
            ["coin"] = wallet["gcoin"]!.DeepClone(),
            ["energy"] = wallet["ge"]!.DeepClone(),
            ["maxEnergy"] = wallet["gmaxE"]!.DeepClone(),
            ["energyChargeTime"] = wallet["geCTime"]?.DeepClone(),
            ["friendshipPoint"] = profile["friendshipPoint"]?.DeepClone(),
            ["chaoticStone"] = profile["chaoticStone"]?.DeepClone(),
            ["ugi"] = wallet,
            ["updateItemList"] = new JsonArray(result.Items.Select(x => (JsonNode)InventoryChanges.ProjectItem(x)).ToArray()),
        };
        var offer = catalog.Offers.GetValueOrDefault(result.Goods) ?? points.Offers[result.Goods].Offer;
        if (offer.Relay is not null) WriteRelay(desc, account);
        if (offer.Loyalty is not null) WriteLoyalty(desc, account);
        var acquiredEnergy = offer.Reward.Type == 2 && (offer.AllianceShopLevel > 0 || result.Free);
        if (acquiredEnergy)
            desc["acquiredEnergy"] = result.Rewards.Where(reward => reward.Type == 2).Sum(reward => reward.Quantity);
        if (result.CashBoxUpdated) desc["dynamicStoryInfo"] = WarPaidEntitlement.CashBox(account);
        if (result.TimedAbility is { } term)
            desc["newTermService"] = new JsonArray(TermNotification(term));
        if (result.CinematicCostumes is { Count: > 0 } costumes) desc["newCostume"] = costumes;
        if (result.Hero is { } hero)
        {
            desc["newHeroList"] = new JsonArray(hero.Hero);
            desc["aro"] = hero.Agent;
            if (hero.Squads is not null) desc["updateSquadList"] = hero.Squads;
        }
        if (result.HeroChanges is { } heroes)
        {
            desc["newHeroList"] = heroes.Heroes;
            if (heroes.Agent is not null) desc["aro"] = heroes.Agent;
            if (heroes.Squads is not null) desc["updateSquadList"] = heroes.Squads;
            if (heroes.Representative is { } representative) desc["repHeroId"] = representative;
        }
        if (result.Chips is { } chips) MailboxResponses.AddJarvis(desc, chips);
        if (offer.Reward.Type is 300 or 307)
            desc["attachList"] = new JsonArray(result.Rewards.Select(x => (JsonNode)new JsonObject
            {
                ["type"] = x.Type, ["value"] = x.Value, ["qty"] = x.Quantity,
                ["hl"] = x.Highlight, ["jp"] = x.Jackpot, ["ahgi"] = 0,
                ["cx"] = offer.ArtifactDraw ? 4 : x.Type == 100 && catalog.EmblemIds.Contains(x.Value) ? 5 :
                    x.Type == 100 && result.Items.Any(item => item.ItemId == x.Value && item.ItemType == ComicCardService.ItemType) ? 3 : 0,
            }).ToArray());
        else if (!acquiredEnergy)
            desc["attachedItemList"] = new JsonArray(result.Rewards.Select(x => (JsonNode)new JsonObject
            {
                ["type"] = x.Type, ["value"] = x.Value, ["qty"] = x.Quantity,
                ["hl"] = x.Highlight, ["orderID"] = 0, ["id"] = 0,
            }).ToArray());
        if (result.Emblems is { } emblems)
        {
            desc["attachEmblemList"] = new JsonArray(emblems.Added.Select(x => (JsonNode)new JsonObject
                { ["level"] = 1, ["emblemID"] = x }).ToArray());
            desc["convertEmblemList"] = new JsonArray(emblems.Converted.Select(x => (JsonNode)new JsonObject
                { ["originalEmblem"] = x.Id, ["replaceItemID"] = x.Material, ["replaceQty"] = x.Quantity }).ToArray());
            desc[EmblemService.StateField] = emblems.State;
        }
        if (result.UsedPoints)
        {
            desc["updateItemList"]!.AsArray().Add(ShopPointItem.Project(account));
            WriteMileage(desc, account, now);
            WriteFirstPurchase(desc, account);
            if (account.Progress.SingleOrDefault(x => x.Name == "vip") is { } vip) desc["vip"] = JsonNode.Parse(vip.ValueJson);
        }
        WriteCounts(desc, result.Counts);
        return Reply(now, desc);
    }

    private static void WriteCounts(JsonObject desc, IReadOnlyList<ShopCount> counts)
    {
        desc["dpc"] = CountRows(counts, x => x.Daily);
        desc["pll"] = CountRows(counts, x => x.Limited);
        desc["plnat"] = new JsonArray(counts.Where(x => x.AvailableAt > 0).Select(x => (JsonNode)new JsonObject
            { ["goodsID"] = x.Goods, ["naTime"] = x.AvailableAt }).ToArray());
        desc["fpi"] = new JsonArray(counts.Where(x => x.NextFreeAt > 0).Select(x => (JsonNode)new JsonObject
            { ["goodsID"] = x.Goods, ["nextTime"] = x.NextFreeAt }).ToArray());
    }

    private static JsonArray CountRows(IReadOnlyList<ShopCount> counts, Func<ShopCount, int> amount) =>
        new(counts.Where(x => amount(x) > 0).Select(x => (JsonNode)new JsonObject
            { ["goodsID"] = x.Goods, ["cnt"] = amount(x) }).ToArray());

    internal static JsonObject TermNotification(JsonObject term) => new()
    {
        ["newAbilityID"] = term["abilityID"]!.DeepClone(), ["newAbilityValue"] = term["value"]!.DeepClone(),
        ["newAbilityExpireTime"] = term["expireTime"]!.DeepClone(), ["newAbilityRewardTime"] = term["rt"]!.DeepClone(),
    };

    private static bool Number(IReadOnlyDictionary<string, string> parameters, string key, out int number) =>
        int.TryParse(parameters.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out number);

    private static JsonObject Reply(long now, JsonObject desc) => new() { ["err"] = 0, ["now"] = now, ["desc"] = desc };
}
