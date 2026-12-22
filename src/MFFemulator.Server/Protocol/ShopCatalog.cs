using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Characters;
using MFFemulator.Game.CinematicBattle;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Server.Catalog;

namespace MFFemulator.Server.Protocol;

public sealed class ShopCatalog
{
    private sealed record EmblemWeightRule(Dictionary<int, int> BaseWeights, Dictionary<int, int> Adjustments);
    private sealed record LoyaltySource(JsonObject Row, HashSet<int> Items, ShopReward[] Preferred, bool RepeatNormal);
    private sealed record EventQuestGroup(int Event, int Token, long Starts, int[] Goods);
    private readonly JsonObject payload;
    private readonly JsonObject source;
    private readonly IReadOnlyDictionary<int, ShopOffer> defaults;
    public string Version { get; }
    public IReadOnlyDictionary<int, ShopOffer> Offers { get; }
    public IReadOnlySet<int> EmblemIds { get; }
    internal IReadOnlyDictionary<int, JsonObject> ListingRows { get; }
    internal IReadOnlySet<int> RequiresListing { get; }
    internal IReadOnlySet<int> HiddenGoods { get; }

    private ShopCatalog(JsonObject source, IReadOnlyDictionary<int, JsonObject> rows,
        IReadOnlyDictionary<int, ShopOffer> offers, IReadOnlySet<int> emblemIds,
        IReadOnlySet<int>? requiresListing = null, IReadOnlyDictionary<int, bool>? listings = null,
        IReadOnlyDictionary<int, ShopReward[]>? packageContents = null)
    {
        this.source = source;
        ListingRows = rows;
        defaults = offers;
        EmblemIds = emblemIds;
        RequiresListing = requiresListing ?? new HashSet<int>();
        listings ??= new Dictionary<int, bool>();
        HiddenGoods = rows.Keys.Where(id => !listings.GetValueOrDefault(id, !RequiresListing.Contains(id))).ToHashSet();
        var visible = rows.Where(entry => !HiddenGoods.Contains(entry.Key)).ToDictionary(entry => entry.Key, entry =>
            listings.ContainsKey(entry.Key) && offers.GetValueOrDefault(entry.Key)?.EventQuest != true
                ? LocalShopConfiguration.ListedRow(entry.Value) : entry.Value);
        payload = Payload(source, visible, offers);
        Offers = offers.ToDictionary(entry => entry.Key, entry =>
        {
            var offer = HiddenGoods.Contains(entry.Key) || listings.ContainsKey(entry.Key) && !entry.Value.EventQuest
                ? LocalShopConfiguration.WithListing(entry.Value, !HiddenGoods.Contains(entry.Key)) : entry.Value;
            return packageContents?.GetValueOrDefault(entry.Key) is { } contents ? offer with { Package = contents } : offer;
        });
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload));
        // Nine decimal digits keep the local revision distinct from today's
        // official timestamp version and the released uniform-only revision 1.
        Version = (100_000_000 + BinaryPrimitives.ReadUInt32BigEndian(hash) % 900_000_000)
            .ToString(CultureInfo.InvariantCulture);
    }

    public JsonObject Catalogue(string? clientVersion)
    {
        var desc = string.Equals(clientVersion, Version, StringComparison.Ordinal)
            ? new JsonObject() : payload.DeepClone().AsObject();
        foreach (var field in new[] { "relayGroupList", "relaySelectGroupList" })
            if (!desc.ContainsKey(field) && payload[field] is { } groups) desc[field] = groups.DeepClone();
        desc["shopVersion"] = Version;
        return desc;
    }

    internal ShopCatalog WithManagement(IReadOnlyDictionary<int, bool> listings, IReadOnlyDictionary<int, ShopReward[]> packages)
        => listings.Count == 0 && packages.Count == 0 ? this :
            new(source, ListingRows, defaults, EmblemIds, RequiresListing, listings, packages);

    public static ShopCatalog Load(string path, string emblemWeightsPath, UniformShopContent uniforms,
        ItemIndexContent items, RewardInventory inventory, EmblemContent emblems, ShopRedemptionContent points,
        NativeHeroShop nativeHeroes, CinematicBattleContent? cinematic = null, string? allianceDrawsPath = null,
        RewardConfiguration? rewardConfiguration = null, MailboxService? mailbox = null,
        JarvisContent? jarvis = null, ItemPackageContent? packages = null, string? eventQuestShopPath = null)
    {
        using var file = File.OpenRead(path);
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        var source = JsonNode.Parse(stream)!.AsObject();
        if ((string?)source["sourceVersion"] != items.ClientVersion ||
            (string?)source["sourceShopVersion"] != uniforms.ShopVersion ||
            (string?)source["sourceSha256"] != uniforms.SourceSha256 ||
            (string?)source["bundleSha256"] != items.Source.BundleSha256 ||
            (string?)source["localizationSha256"] != items.Source.LocalizationBundleSha256 ||
            (string?)source["probabilityRevision"] != emblems.ProbabilityRevision)
            throw new InvalidDataException("Shop catalog sources do not match the loaded content.");

        var goods = source["goods"]!.AsObject();
        if (goods.Count + (int)source["uniformCount"]! + (int)source["billingCount"]! != (int)source["sourceCount"]! ||
            uniforms.Goods.Count > (int)source["uniformCount"]!)
            throw new InvalidDataException("Shop catalog coverage does not match its source.");

        var eventQuestGoods = LoadEventQuestGoods(eventQuestShopPath, source, goods);
        var definitions = items.Items.ToDictionary(x => x.ItemId);
        var draws = source["draws"]!.Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        var allianceTerms = LoadAllianceDraws(draws, source, allianceDrawsPath);
        var guarantees = AddEmblemWeights(draws, source, emblemWeightsPath, emblems, rewardConfiguration);
        var artifactCandidates = source["artifactCandidates"]!
            .Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        var (artifactDraws, artifactGuarantees) = LoadArtifactDraws(artifactCandidates, goods, items, inventory, rewardConfiguration);
        var equalCandidates = source["equalCandidates"]!
            .Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        var guaranteedCandidates = source["guaranteedCandidates"]!
            .Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        var advantageGoods = source["advantageGoods"]!.Deserialize<HashSet<int>>()!;
        var loyaltyRules = LoyaltyRules(source).SelectMany(rule =>
                new[] { I(rule.Row, "goodsID"), I(rule.Row, "goodsID2") }.Where(id => id > 0)
                    .Select(id => (Id: id, Rule: rule)))
            .ToDictionary(entry => entry.Id, entry => entry.Rule);
        var conditionalGoods = source["conditionalGoods"]!.Deserialize<HashSet<int>>()!;
        var conditionGoods = source["conditionGoods"]?.Deserialize<HashSet<int>>() ?? conditionalGoods;
        var relayGroups = RelayGroups(source);
        var relaySteps = relayGroups.SelectMany(group => group.Select(row => (Row: row, Group: group)))
            .ToDictionary(x => I(x.Row, "goodsID"), x => new ShopRelayStep(x.Group.Key, I(x.Row, "stepID"),
                x.Group.Select(row => I(row, "stepID")).Distinct().Count() != x.Group.Count()));
        var regularMenus = source["menus"]!.AsArray().OfType<JsonObject>()
            .Where(row => I(row, "smmt") == 0 && I(row, "smyn") == 0)
            .Select(row => I(row, "smca")).ToHashSet();
        var selectors = source["selectors"]!.Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        var supportHeroPrices = source["supportHeroPrices"]!.Deserialize<Dictionary<int, int>>(JsonSerializerOptions.Web)!;
        if (supportHeroPrices.Count == 0 || supportHeroPrices.Any(x => x.Key <= 0 || x.Value <= 0))
            throw new InvalidDataException("Invalid VIP support shop prices.");
        var rows = uniforms.Goods.ToDictionary(pair => pair.Key, pair => pair.Value.Row);
        var offers = new Dictionary<int, ShopOffer>();
        var requiresListing = new HashSet<int>();
        var deluxeGoods = cinematic?.DeluxeOffers.Values.ToDictionary(offer => offer.GoodsId) ?? [];
        foreach (var (key, raw) in goods)
        {
            var row = raw!.AsObject();
            var id = I(row, "id");
            if (key != id.ToString(CultureInfo.InvariantCulture) || id <= 0 || rows.ContainsKey(id) || I(row, "pT") == 6)
                throw new InvalidDataException("Invalid shop catalog goods identity.");
            if (points.Offers.ContainsKey(id)) continue;
            var priceType = I(row, "pT");
            var priceItem = I(row, "pID");
            if (priceType == 100 && priceItem == ShopPointItem.Id ||
                I(row, "gT") == 100 && I(row, "gV") == ShopPointItem.Id)
                throw new InvalidDataException("The display token also belongs to the ordinary shop catalog.");
            var category = I(row, "cate");
            var reward = new ShopReward(I(row, "gT"), I(row, "gV"), I(row, "gQ"));
            var artifactDraw = category == 34 && reward.Type == 300;
            var artifactEqual = artifactDraw && artifactDraws.ContainsKey(reward.Value);
            var localGuarantee = guaranteedCandidates.GetValueOrDefault(id);
            var loyaltySource = loyaltyRules.GetValueOrDefault(id);
            var bonus = (artifactEqual || localGuarantee is not null) && I(row, "bT") != 0
                ? new ShopReward(I(row, "bT"), I(row, "bV"), I(row, "bQ")) : null;
            if (bonus is not null && (!inventory.CanGrantFixed(bonus.Type, bonus.Value) || bonus.Quantity <= 0))
                throw new InvalidDataException($"Shop bonus for goods {id} is not deliverable.");
            var freeMode = I(row, "fB");
            var freeCooldown = I(row, "fBT");
            var levelFilterType = I(row, "filterType");
            var filterValue = I(row, "filterValue");
            var deluxe = deluxeGoods.GetValueOrDefault(id);
            var relay = relaySteps.GetValueOrDefault(id);
            var eventQuest = eventQuestGoods.Contains(id);
            var ordinaryCategory = category is 1 or 2 or 6 or 13 or 14 or 16 or 17 or 20 or 21 or 22 or 25 or 26 or 27
                or 28 or 31 or 34 or 37 or 38 or 40 or 43 or 51 or 54 or 55 or 56 or 62 || eventQuest;
            var regularRelay = relay is not null && !conditionGoods.Contains(id) && category is 23 or 44;
            var manualListing = !ordinaryCategory && !regularRelay || (bool?)row["vis"] != true && deluxe is null;
            var allianceLevel = category == 14 ? I(row, "rVG") : 0;
            if (!ordinaryCategory && !regularRelay && !regularMenus.Contains(category) ||
                relay is not null && !regularRelay ||
                manualListing && (conditionalGoods.Contains(id) ||
                    new[] { "cG", "tT", "tV", "tQ", "tMM" }.Any(field => I(row, field) != 0)) ||
                priceType is not (1 or 2 or 3 or 5 or 100) ||
                (priceType == 100 && !definitions.ContainsKey(priceItem)) ||
                (category == 14 ? allianceLevel <= 0 || priceType != 100 || priceItem != 23 : I(row, "rVG") != 0) ||
                I(row, "price") <= 0 || I(row, "pS") < 0 || freeMode is not (0 or 1 or 2) ||
                freeMode == 1 && freeCooldown <= 0 || freeCooldown < 0 ||
                freeMode == 2 && freeCooldown == 0 && I(row, "lbc") <= 0 ||
                bonus is null && I(row, "bT") != 0 ||
                new[] { "cID", "vVG", "sell", "requestId", "lG", "fpp", "mQ", "webLink" }
                    .Any(field => I(row, field) != 0) ||
                levelFilterType is not (0 or 1 or 2)) continue;

            var resetType = I(row, "resetT");
            var resetValue = I(row, "resetV");
            if (resetType is not (0 or 1 or 2) || resetType == 1 && resetValue is not (>= 1 and <= 28) ||
                resetType == 2 && resetValue is not (>= 1 and <= 7)) continue;
            var allianceTerm = category == 14 && reward.Type == 500
                ? allianceTerms.GetValueOrDefault(reward.Value) : null;
            var recruitment = category == 17 && priceType == 2 && reward is { Type: 100, Quantity: 1 } &&
                I(row, "lbc") == 1 && resetType == 0 ? nativeHeroes.Offer(reward.Value) : null;
            var guaranteed = artifactEqual && reward.Quantity == 9
                ? artifactGuarantees.GetValueOrDefault(reward.Value) : guarantees.GetValueOrDefault(id);
            var equal = reward.Type == 300 && !artifactEqual && !draws.ContainsKey(reward.Value)
                ? equalCandidates.GetValueOrDefault(reward.Value) : null;
            var candidates = reward.Type switch
            {
                300 => artifactEqual ? artifactDraws[reward.Value] : draws.GetValueOrDefault(reward.Value) ?? equal,
                307 => mailbox?.SelectorCandidates(reward.Value)?.ToArray() ?? selectors.GetValueOrDefault(reward.Value),
                _ => null,
            };
            var package = (reward.Type == 103 || regularRelay && reward.Type == 100) && reward.Quantity == 1
                ? packages?.Packages.GetValueOrDefault(reward.Value) : null;
            bool Deliverable(ShopReward x) => x.Quantity > 0 &&
                (inventory.CanGrantFixed(x.Type, x.Value) ||
                    x is { Type: 100, Quantity: 1 } &&
                        (emblems.Emblems.ContainsKey(x.Value) || jarvis?.Chips.ContainsKey(x.Value) == true) ||
                    mailbox?.SupportsShopCandidate(reward.Value, x) == true);
            var eventContainer = eventQuest && reward is { Type: 100, Quantity: > 0 } &&
                definitions.TryGetValue(reward.Value, out var container) &&
                ItemPackageContent.IsContainer(container.ItemType) &&
                packages?.Packages.GetValueOrDefault(container.UseValue) is { Length: > 0 } eventContents &&
                eventContents.All(attachment => mailbox?.SupportsPurchasedPackageReward(attachment, container.UseValue) == true);
            var preferred = loyaltySource is { Preferred.Length: > 0 } && loyaltySource.Preferred.All(Deliverable)
                ? loyaltySource.Preferred : null;
            var loyaltyReady = loyaltySource is not null && preferred is not null;
            var supported = reward.Type switch
            {
                300 => reward.Quantity > 0 && (!advantageGoods.Contains(id) || loyaltyReady) &&
                    (reward.Quantity != 9 || guaranteed is not null ||
                        loyaltyReady && loyaltySource!.RepeatNormal ||
                        localGuarantee is { Length: > 0 } && localGuarantee.All(Deliverable)) &&
                    candidates is { Length: > 0 } && candidates.All(x => x.Weight >= 0 && Deliverable(x)) &&
                    (equal is not null || artifactEqual || candidates.Sum(x => x.Weight) == 1_000_000),
                307 => reward.Quantity == 1 && candidates is { Length: > 0 } &&
                    candidates.All(Deliverable) &&
                    candidates.Select(x => x.Value).Distinct().Count() == candidates.Length,
                500 => reward.Quantity == 1 && allianceTerm is not null,
                _ => eventContainer || Deliverable(reward) && (reward.Type != 100 || !emblems.Emblems.ContainsKey(reward.Value)),
            };
            if (package is not null)
                supported = package.Length > 0 && package.All(attachment =>
                    mailbox?.SupportsPurchasedPackageReward(attachment, reward.Value) == true);
            if (regularRelay && package is null) continue;
            if (!supported && deluxe is null && recruitment is null) continue;
            if (manualListing) requiresListing.Add(id);
            ShopLoyalty? loyalty = null;
            if (loyaltySource is not null && preferred is not null)
            {
                var pool = I(loyaltySource.Row, "pID2");
                var outcomes = preferred.Any(x => x.Weight > 0)
                    ? rewardConfiguration?.ApplyDraw("shop-loyalty", "商城累计保底", pool, preferred) ?? preferred
                    : ApplyEqualDraw(rewardConfiguration, "shop-loyalty", "商城累计保底", pool, preferred);
                loyalty = new(I(loyaltySource.Row, "ID"), I(loyaltySource.Row, "max"), loyaltySource.Items, outcomes);
            }
            if (reward.Type == 300 && !artifactEqual && candidates is not null)
            {
                candidates = equal is not null
                    ? ApplyEqualDraw(rewardConfiguration, "shop", "商城购买", reward.Value, candidates)
                    : rewardConfiguration?.ApplyDraw("shop", "商城购买", reward.Value, candidates) ?? candidates;
                if (localGuarantee is not null && guaranteed is null)
                    guaranteed = localGuarantee.Any(x => x.Weight > 0)
                        ? rewardConfiguration?.ApplyDraw("shop-guarantee", "商城十连保底", reward.Value, localGuarantee) ?? localGuarantee
                        : ApplyEqualDraw(rewardConfiguration, "shop-guarantee", "商城十连保底", reward.Value, localGuarantee);
                if (loyaltySource?.RepeatNormal == true) guaranteed = candidates;
            }
            var offer = new ShopOffer(id, priceType, priceItem, I(row, "price"), I(row, "pS"), L(row, "st"), L(row, "et"),
                L(row, "sst"), L(row, "set"), I(row, "dbq"), I(row, "lbc"), resetType, resetValue,
                levelFilterType == 1 ? filterValue : 0, reward, candidates,
                category == 20 ? supportHeroPrices : null, guaranteed, recruitment, allianceLevel, allianceTerm,
                freeMode, freeMode == 0 ? 0 : freeCooldown, artifactDraw, bonus, levelFilterType == 2 ? filterValue : 0,
                relay, package, loyalty, eventQuest);
            if (offer.Starts < 0 || offer.Ends != 0 && offer.Ends <= offer.Starts || offer.DailyLimit < 0 || offer.Limit < 0)
                throw new InvalidDataException("Invalid shop offer schedule or count.");
            offers.Add(id, offer);
            rows.Add(id, row);
        }
        foreach (var group in relayGroups.Where(group => group.Any(row => !offers.ContainsKey(I(row, "goodsID")))))
            foreach (var row in group)
            {
                var id = I(row, "goodsID");
                offers.Remove(id);
                rows.Remove(id);
                requiresListing.Remove(id);
            }
        if (offers.Count == 0) throw new InvalidDataException("Shop catalog has no applicable non-uniform offers.");
        if (!deluxeGoods.Keys.All(offers.ContainsKey)) throw new InvalidDataException("A registered Legendary Battle offer is unavailable in the catalog.");
        foreach (var (id, row) in points.Rows)
            rows.Add(id, row);
        return new ShopCatalog(source, rows, offers, emblems.Emblems.Keys.ToHashSet(), requiresListing);
    }

    private static HashSet<int> LoadEventQuestGoods(string? path, JsonObject source, JsonObject goods)
    {
        if (path is null) return [];
        var data = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        if ((int?)data["schemaVersion"] != 1 ||
            !new[] { "sourceVersion", "clientBuild", "sourceShopVersion", "sourceSha256", "bundleSha256" }
                .All(field => JsonNode.DeepEquals(data[field], source[field])))
            throw new InvalidDataException("Event quest shop listings do not match the catalog version.");

        var groups = data["groups"]?.Deserialize<EventQuestGroup[]>(JsonSerializerOptions.Web);
        var result = new HashSet<int>();
        if (groups is not { Length: > 0 } || groups.DistinctBy(group => group.Event).Count() != groups.Length)
            throw new InvalidDataException("Event quest shop listings contain invalid groups.");
        foreach (var group in groups)
        {
            if (group.Event <= 0 || group.Token <= 0 || group.Starts <= 0 || group.Goods is not { Length: > 0 })
                throw new InvalidDataException("Event quest shop listings contain an invalid window or currency.");
            foreach (var id in group.Goods)
            {
                if (goods[id.ToString(CultureInfo.InvariantCulture)] is not JsonObject row ||
                    I(row, "cate") != 12 || I(row, "pT") != 100 || I(row, "pID") != group.Token ||
                    L(row, "st") != group.Starts || L(row, "et") <= group.Starts || !result.Add(id))
                    throw new InvalidDataException("Event quest shop listing does not match its source goods.");
            }
        }
        return result;
    }

    private static ShopReward[] ApplyEqualDraw(RewardConfiguration? configuration, string scope, string group, int pool,
        ShopReward[] candidates) => configuration?.ApplyEqualDraw(scope, group, pool, candidates) ??
            candidates.Select(candidate => candidate with { Weight = 1 }).ToArray();

    private static (Dictionary<int, ShopReward[]> Normal, Dictionary<int, ShopReward[]> Guaranteed) LoadArtifactDraws(
        IReadOnlyDictionary<int, ShopReward[]> candidates, JsonObject goods, ItemIndexContent items,
        RewardInventory inventory, RewardConfiguration? configuration)
    {
        var artifactItems = items.Items.Where(item => item.ItemType == ArtifactService.ItemType)
            .ToDictionary(item => item.ItemId);
        var withGuarantee = goods.Select(entry => entry.Value).OfType<JsonObject>().Where(row =>
            I(row, "cate") == 34 && I(row, "gT") == 300 && I(row, "gQ") == 9).Select(row => I(row, "gV")).ToHashSet();
        var normal = new Dictionary<int, ShopReward[]>();
        var guaranteed = new Dictionary<int, ShopReward[]>();
        foreach (var (pool, rows) in candidates)
        {
            if (rows.Length == 0 || rows.Select(row => row.Value).Distinct().Count() != rows.Length ||
                rows.Any(row => row is not { Type: 100, Quantity: 1, Weight: 0 } ||
                    !artifactItems.ContainsKey(row.Value) || !inventory.CanAdd(row.Value)))
                throw new InvalidDataException($"Invalid unweighted artifact shop pool {pool}.");
            normal.Add(pool, ApplyEqualDraw(configuration, "shop-artifact", "神器商城", pool, rows));
            if (!withGuarantee.Contains(pool)) continue;
            // The target product descriptions promise a 3-star character-specific artifact.
            var special = rows.Where(row => artifactItems[row.Value] is { Grade: 3, UseValue: > 0 }).ToArray();
            if (special.Length == 0)
                throw new InvalidDataException($"Artifact shop pool {pool} has no guaranteed candidates.");
            guaranteed.Add(pool, ApplyEqualDraw(configuration, "shop-artifact-guarantee", "神器商城保底", pool, special));
        }
        return (normal, guaranteed);
    }

    private static IGrouping<int, JsonObject>[] RelayGroups(JsonObject source) =>
        source["relayGoods"] is JsonArray rows
            ? rows.OfType<JsonObject>().GroupBy(row => I(row, "groupID")).ToArray() : [];

    private static IEnumerable<LoyaltySource> LoyaltyRules(JsonObject source) =>
        source["advantages"]?.Deserialize<Dictionary<int, LoyaltySource>>(JsonSerializerOptions.Web)?.Values
            ?? Enumerable.Empty<LoyaltySource>();

    private static JsonObject Payload(JsonObject source, Dictionary<int, JsonObject> goods,
        IReadOnlyDictionary<int, ShopOffer> offers)
    {
        var categories = goods.Values.Select(x => I(x, "cate")).ToHashSet();
        categories.Add(30); // The client builds the first purchase menu from the active event.
        var menus = source["menus"]!.AsArray().OfType<JsonObject>().ToArray();
        var shortcuts = new Dictionary<int, int[]>
        {
            [172] = [6, 31], [119] = [20, 21, 22], [158] = [37, 38],
            [173] = [40], [177] = [51], [189] = [54],
        };
        var groups = menus.Where(x => I(x, "smsme") != 0 && categories.Contains(I(x, "smca")))
            .Select(x => I(x, "smme")).ToHashSet();
        var menuRows = menus.Where(x => categories.Contains(I(x, "smca")) ||
            I(x, "smca") == 999 && shortcuts.TryGetValue(I(x, "smsi"), out var shopCategories) &&
                shopCategories.Any(categories.Contains) ||
            I(x, "smca") == 0 && I(x, "smsme") == 0 && groups.Contains(I(x, "smme")));

        var slots = new[] { "gID1", "gID2", "gID3", "gID4", "gID5" };
        var bundles = source["bundles"]!.AsArray().OfType<JsonObject>()
            .Where(x => slots.Any(slot => goods.ContainsKey(I(x, slot))))
            .Select(x =>
            {
                var row = x.DeepClone().AsObject();
                foreach (var slot in slots)
                    if (!goods.ContainsKey(I(row, slot))) row[slot] = 0;
                return row;
            });
        var payload = new JsonObject
        {
            ["goodsList"] = new JsonArray(goods.OrderBy(x => x.Key).Select(x => (JsonNode)Sorted(x.Value)).ToArray()),
            ["shopMenu"] = new JsonArray(menuRows.OrderBy(x => I(x, "smid")).Select(x => (JsonNode)Sorted(x)).ToArray()),
            ["bundle"] = new JsonArray(bundles.OrderBy(x => I(x, "bID")).Select(x => (JsonNode)Sorted(x)).ToArray()),
        };
        var relays = RelayGroups(source).Where(group => group.All(row =>
            goods.ContainsKey(I(row, "goodsID")) && offers.GetValueOrDefault(I(row, "goodsID"))?.Relay is not null)).ToArray();
        if (relays.Length > 0)
        {
            payload["relayGoodsList"] = new JsonArray(relays.SelectMany(group => group).Select(row => row.DeepClone()).ToArray());
            payload["relayGroupList"] = RelayIds(select: false);
            payload["relaySelectGroupList"] = RelayIds(select: true);
        }
        var loyalty = LoyaltyRules(source).Where(rule =>
            new[] { I(rule.Row, "goodsID"), I(rule.Row, "goodsID2") }.Any(id =>
                goods.ContainsKey(id) && offers.GetValueOrDefault(id)?.Loyalty is not null)).ToArray();
        if (loyalty.Length > 0)
        {
            payload["pickAdvantage"] = new JsonArray(loyalty.Select(rule => rule.Row.DeepClone()).ToArray());
            payload["pickAdvantageItem"] = new JsonArray(loyalty.Select(rule => (JsonNode)new JsonObject
            {
                ["groupID"] = I(rule.Row, "pItem"),
                ["itemID"] = new JsonArray(rule.Items.Order().Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            }).ToArray());
        }
        return payload;

        JsonArray RelayIds(bool select) => new(relays.Where(group => offers[I(group.First(), "goodsID")].Relay!.Select == select)
            .Select(group => (JsonNode?)JsonValue.Create(group.Key)).ToArray());
    }

    private static JsonObject Sorted(JsonObject row) => new(row.OrderBy(field => field.Key, StringComparer.Ordinal)
        .Select(field => KeyValuePair.Create(field.Key, field.Value?.DeepClone())));

    private static Dictionary<int, AllianceExperienceTerm> LoadAllianceDraws(Dictionary<int, ShopReward[]> draws,
        JsonObject source, string? path)
    {
        if (path is null) return [];
        var data = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        if (!new[] { "sourceVersion", "bundleSha256", "probabilityRevision" }
            .All(field => JsonNode.DeepEquals(data[field], source[field])))
            throw new InvalidDataException("Alliance Shop odds do not match the catalog version.");
        foreach (var (pool, rewards) in data["draws"]!.Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!)
            draws.TryAdd(pool, rewards);
        var terms = data["experienceTerms"]?.Deserialize<Dictionary<int, AllianceExperienceTerm>>(JsonSerializerOptions.Web) ?? [];
        if (terms.Any(entry => entry.Key != entry.Value.Group || !entry.Value.IsValid()))
            throw new InvalidDataException("Alliance Shop has an invalid timed experience term.");
        return terms;
    }

    private static Dictionary<int, ShopReward[]> AddEmblemWeights(Dictionary<int, ShopReward[]> draws,
        JsonObject source, string path, EmblemContent emblems, RewardConfiguration? rewardConfiguration)
    {
        var rules = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        if ((string?)rules["sourceVersion"] != emblems.SourceVersion || (string?)rules["referenceRevision"] != emblems.ProbabilityRevision)
            throw new InvalidDataException("Shop emblem weights do not match the current content references.");
        var pools = rules["pools"]!.Deserialize<Dictionary<int, EmblemWeightRule>>(JsonSerializerOptions.Web)!;
        var candidates = source["emblemCandidates"]!.Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        foreach (var (pool, rule) in pools)
        {
            if (draws.ContainsKey(pool)) continue; // A complete public export supersedes the rates reconstructed from the UI.
            if (!candidates.TryGetValue(pool, out var rewards) || rewards.Length == 0 ||
                rewards.Any(r => r.Type != 100 || r.Quantity != 1 || !emblems.Emblems.ContainsKey(r.Value)) ||
                rewards.Select(x => x.Value).Distinct().Count() != rewards.Length ||
                !rule.Adjustments.Keys.All(key => rewards.Any(x => x.Value == key)) ||
                !rewards.Select(x => emblems.Emblems[x.Value].Rarity).ToHashSet().SetEquals(rule.BaseWeights.Keys))
                throw new InvalidDataException("Shop emblem weights do not cover the current candidates.");
            var weighted = rewards.OrderBy(x => x.Value).Select(reward => reward with
            {
                Weight = checked(rule.BaseWeights[emblems.Emblems[reward.Value].Rarity] + rule.Adjustments.GetValueOrDefault(reward.Value)),
            }).ToArray();
            if (weighted.Any(x => x.Weight <= 0) || weighted.Sum(x => x.Weight) != 1_000_000)
                throw new InvalidDataException("Invalid shop emblem probability pool.");
            draws.Add(pool, weighted);
        }
        var guarantees = new Dictionary<int, ShopReward[]>();
        foreach (var (goods, pool) in rules["guarantees"]!.Deserialize<Dictionary<int, int>>()!)
        {
            var row = source["goods"]![goods.ToString(CultureInfo.InvariantCulture)]!.AsObject();
            if (I(row, "gT") != 300 || I(row, "gQ") != 9 ||
                !draws.TryGetValue(I(row, "gV"), out var normal) ||
                !candidates.TryGetValue(pool, out var rare) || rare.Length == 0 ||
                rare.Any(x => x.Type != 100 || x.Quantity != 1 || emblems.Emblems.GetValueOrDefault(x.Value)?.Rarity != 3) ||
                rare.Select(x => x.Value).Distinct().Count() != rare.Length ||
                !normal.Where(x => emblems.Emblems.GetValueOrDefault(x.Value)?.Rarity == 3)
                    .Select(x => x.Value).ToHashSet().SetEquals(rare.Select(x => x.Value)))
                throw new InvalidDataException("Invalid guaranteed rare emblem slot.");
            var rewards = rare.OrderBy(x => x.Value).Select((x, i) =>
                x with { Weight = 1_000_000 / rare.Length + (i < 1_000_000 % rare.Length ? 1 : 0) }).ToArray();
            guarantees.Add(goods, rewardConfiguration?.ApplyDraw("shop", "商城购买", pool, rewards) ?? rewards);
        }
        return guarantees;
    }

    private static int I(JsonObject row, string field) => (int?)row[field] ?? 0;
    private static long L(JsonObject row, string field) => (long?)row[field] ?? 0;
}
