using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.CinematicBattle;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Server.Protocol;

public sealed class ShopCatalog
{
    private sealed record EmblemWeightRule(Dictionary<int, int> BaseWeights, Dictionary<int, int> Adjustments);
    private readonly JsonObject payload;
    public string Version { get; }
    public IReadOnlyDictionary<int, ShopOffer> Offers { get; }
    public IReadOnlySet<int> EmblemIds { get; }

    private ShopCatalog(JsonObject payload, IReadOnlyDictionary<int, ShopOffer> offers, IReadOnlySet<int> emblemIds)
    {
        this.payload = payload;
        Offers = offers;
        EmblemIds = emblemIds;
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
        desc["shopVersion"] = Version;
        return desc;
    }

    public static ShopCatalog Load(string path, string emblemWeightsPath, UniformShopContent uniforms,
        ItemIndexContent items, RewardInventory inventory, EmblemContent emblems, ShopRedemptionContent points,
        NativeHeroShop nativeHeroes, CinematicBattleContent? cinematic = null)
    {
        using var file = File.OpenRead(path);
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        var source = JsonNode.Parse(stream)!.AsObject();
        if ((string?)source["sourceVersion"] != items.ClientVersion ||
            (string?)source["sourceShopVersion"] != uniforms.ShopVersion ||
            (string?)source["sourceSha256"] != uniforms.SourceSha256 ||
            (string?)source["bundleSha256"] != items.Source.BundleSha256 ||
            (string?)source["probabilityRevision"] != emblems.ProbabilityRevision)
            throw new InvalidDataException("Shop catalog sources do not match the loaded content.");

        var goods = source["goods"]!.AsObject();
        if (goods.Count + (int)source["uniformCount"]! + (int)source["billingCount"]! != (int)source["sourceCount"]! ||
            uniforms.Goods.Count > (int)source["uniformCount"]!)
            throw new InvalidDataException("Shop catalog coverage does not match its source.");
        var definitions = items.Items.Select(x => x.ItemId).ToHashSet();
        var draws = source["draws"]!.Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        var guarantees = AddEmblemWeights(draws, source, emblemWeightsPath, emblems);
        var advantageGoods = source["advantageGoods"]!.Deserialize<HashSet<int>>()!;
        var selectors = source["selectors"]!.Deserialize<Dictionary<int, ShopReward[]>>(JsonSerializerOptions.Web)!;
        var supportHeroPrices = source["supportHeroPrices"]!.Deserialize<Dictionary<int, int>>(JsonSerializerOptions.Web)!;
        if (supportHeroPrices.Count == 0 || supportHeroPrices.Any(x => x.Key <= 0 || x.Value <= 0))
            throw new InvalidDataException("Invalid VIP support shop prices.");
        var rows = uniforms.Goods.ToDictionary(pair => pair.Key, pair => pair.Value.Row);
        var offers = new Dictionary<int, ShopOffer>();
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
            var deluxe = deluxeGoods.GetValueOrDefault(id);
            // These entrances use the common goods list and known wallet or
            // inventory state. Event and alliance offers also need account
            // or operating state before their transactions can be exposed.
            if (category is not (1 or 2 or 6 or 13 or 16 or 17 or 20 or 21 or 22 or 25 or 26 or 27 or 28 or 31 or 34 or 37 or 38 or 40 or 43 or 51 or 54 or 55 or 62)
                || deluxe is null && (bool?)row["vis"] != true || priceType is not (1 or 2 or 3 or 5 or 100) ||
                (priceType == 100 && !definitions.Contains(priceItem)) ||
                I(row, "price") <= 0 || I(row, "pS") < 0 ||
                new[] { "fB", "cID", "rVG", "vVG", "sell", "requestId", "bT", "lG", "fpp", "mQ", "webLink" }
                    .Any(field => I(row, field) != 0) ||
                I(row, "filterType") is not (0 or 1)) continue;

            var resetType = I(row, "resetT");
            var resetValue = I(row, "resetV");
            if (resetType is not (0 or 1 or 2) || resetType == 1 && resetValue is not (>= 1 and <= 28) ||
                resetType == 2 && resetValue is not (>= 1 and <= 7)) continue;
            var reward = new ShopReward(I(row, "gT"), I(row, "gV"), I(row, "gQ"));
            var recruitment = category == 17 && priceType == 2 && reward is { Type: 100, Quantity: 1 } &&
                I(row, "lbc") == 1 && resetType == 0 ? nativeHeroes.Offer(reward.Value) : null;
            var guaranteed = guarantees.GetValueOrDefault(id);
            var candidates = reward.Type switch
            {
                300 => draws.GetValueOrDefault(reward.Value),
                307 => selectors.GetValueOrDefault(reward.Value),
                _ => null,
            };
            bool Deliverable(ShopReward x) => x.Quantity > 0 &&
                (CurrencyChanges.RewardResource(x.Type) is not null || x.Type == 100 &&
                    (inventory.CanAdd(x.Value) || x.Quantity == 1 && emblems.Emblems.ContainsKey(x.Value)));
            var supported = reward.Type switch
            {
                300 => reward.Quantity > 0 && !advantageGoods.Contains(id) &&
                    (reward.Quantity != 9 || guaranteed is not null) && candidates is { Length: > 0 } &&
                    candidates.All(x => x.Weight >= 0 && Deliverable(x)) && candidates.Sum(x => x.Weight) == 1_000_000,
                307 => reward.Quantity == 1 && candidates is { Length: > 0 } &&
                    candidates.All(x => x.Type == 100 && Deliverable(x)) &&
                    candidates.Select(x => x.Value).Distinct().Count() == candidates.Length,
                _ => Deliverable(reward) && (reward.Type != 100 || !emblems.Emblems.ContainsKey(reward.Value)),
            };
            if (!supported && deluxe is null && recruitment is null) continue;
            var offer = new ShopOffer(id, priceType, priceItem, I(row, "price"), I(row, "pS"), L(row, "st"), L(row, "et"),
                L(row, "sst"), L(row, "set"), I(row, "dbq"), I(row, "lbc"), resetType, resetValue,
                I(row, "filterType") == 1 ? I(row, "filterValue") : 0, reward, candidates,
                category == 20 ? supportHeroPrices : null, guaranteed, recruitment);
            if (offer.Starts < 0 || offer.Ends != 0 && offer.Ends <= offer.Starts || offer.DailyLimit < 0 || offer.Limit < 0)
                throw new InvalidDataException("Invalid shop offer schedule or count.");
            offers.Add(id, offer);
            rows.Add(id, row);
        }
        if (offers.Count == 0) throw new InvalidDataException("Shop catalog has no applicable non-uniform offers.");
        if (!deluxeGoods.Keys.All(offers.ContainsKey)) throw new InvalidDataException("A registered Legendary Battle offer is unavailable in the catalog.");
        foreach (var (id, row) in points.Rows)
            rows.Add(id, row);
        return new ShopCatalog(Payload(source, rows), offers, emblems.Emblems.Keys.ToHashSet());
    }

    private static JsonObject Payload(JsonObject source, Dictionary<int, JsonObject> goods)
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
        return new JsonObject
        {
            ["goodsList"] = new JsonArray(goods.OrderBy(x => x.Key).Select(x => (JsonNode)Sorted(x.Value)).ToArray()),
            ["shopMenu"] = new JsonArray(menuRows.OrderBy(x => I(x, "smid")).Select(x => (JsonNode)Sorted(x)).ToArray()),
            ["bundle"] = new JsonArray(bundles.OrderBy(x => I(x, "bID")).Select(x => (JsonNode)Sorted(x)).ToArray()),
        };
    }

    private static JsonObject Sorted(JsonObject row) => new(row.OrderBy(field => field.Key, StringComparer.Ordinal)
        .Select(field => KeyValuePair.Create(field.Key, field.Value?.DeepClone())));

    private static Dictionary<int, ShopReward[]> AddEmblemWeights(Dictionary<int, ShopReward[]> draws,
        JsonObject source, string path, EmblemContent emblems)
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
            guarantees.Add(goods, rare.OrderBy(x => x.Value).Select((x, i) =>
                x with { Weight = 1_000_000 / rare.Length + (i < 1_000_000 % rare.Length ? 1 : 0) }).ToArray());
        }
        return guarantees;
    }

    private static int I(JsonObject row, string field) => (int?)row[field] ?? 0;
    private static long L(JsonObject row, string field) => (long?)row[field] ?? 0;
}
