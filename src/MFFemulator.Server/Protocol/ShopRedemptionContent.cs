using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Server.Protocol;

public sealed class ShopRedemptionContent
{
    private sealed record Source(string SourceVersion, string SourceShopVersion, string SourceSha256,
        string LocalizationSha256, string ProbabilityRevision, OfferRow[] Offers, int[] VipThresholds, ShopMileageTier[] MileageTiers,
        int FirstPurchaseSelector, Dictionary<int, ShopReward[]> PointSelectors);
    private sealed record OfferRow(int Id, string? Name, int Price, int DailyLimit, int Limit, long Starts, long Ends,
        int ResetType, int ResetValue, int Mileage, int VipGain, ShopReward Primary, ShopReward[] Bonus, TimedShopReward[] Timed,
        JsonObject ClientRow, WarPaidEntitlement? War);

    private ShopRedemptionContent(IReadOnlyDictionary<int, PointShopOffer> offers, IReadOnlyDictionary<int, JsonObject> rows,
        PaidShopProgress progress, IReadOnlyDictionary<int, string> names, IReadOnlySet<int>? hidden = null)
    {
        Offers = offers;
        Rows = rows;
        Progress = progress;
        Names = names;
        this.hidden = hidden;
    }

    public IReadOnlyDictionary<int, PointShopOffer> Offers { get; }
    internal IReadOnlyDictionary<int, JsonObject> Rows { get; }
    public PaidShopProgress Progress { get; }
    internal IReadOnlyDictionary<int, string> Names { get; }
    private readonly IReadOnlySet<int>? hidden;

    internal ShopRedemptionContent WithManagement(IReadOnlyDictionary<int, PointShopOffer> offers, IReadOnlySet<int> hidden) =>
        new(offers, Rows, Progress, Names, hidden);

    public static ShopRedemptionContent Load(string path, UniformShopContent uniformShop, ItemIndexContent items,
        ItemPackageContent packages, RewardInventory inventory, MailboxService mailbox)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var source = JsonSerializer.Deserialize<Source>(gzip, JsonSerializerOptions.Web);
        if (source is null || source.SourceVersion != items.ClientVersion || source.SourceShopVersion != uniformShop.ShopVersion ||
            source.SourceSha256 != uniformShop.SourceSha256 || source.ProbabilityRevision != packages.ProbabilityRevision ||
            source.LocalizationSha256 != items.Source.LocalizationBundleSha256 ||
            source.VipThresholds.Length == 0 || source.VipThresholds[0] <= 0 ||
            !source.VipThresholds.SequenceEqual(source.VipThresholds.Distinct().Order()) ||
            !packages.ShopHeroChoices.ContainsKey(source.FirstPurchaseSelector) ||
            source.MileageTiers.Length == 0 ||
            source.MileageTiers.Any(x => x.Group <= 0 || x.Grade <= 1 || x.Points <= 0 || x.Reward.Quantity <= 0) ||
            source.MileageTiers.Select(x => (x.Group, x.Grade)).Distinct().Count() != source.MileageTiers.Length ||
            source.Offers.Length == 0 || source.Offers.Select(x => x.Id).Distinct().Count() != source.Offers.Length)
            throw new InvalidDataException("Local shop redemption content does not match its source.");
        if (!items.Items.Any(x => x.ItemId == ShopPointItem.Id && x.ItemType == ShopPointItem.Type))
            throw new InvalidDataException("The client does not have the point shop's display token.");
        var offers = new Dictionary<int, PointShopOffer>();
        var rows = new Dictionary<int, JsonObject>();
        var names = new Dictionary<int, string>();
        foreach (var row in source.Offers)
        {
            var priceType = (int?)row.ClientRow?["pT"] ?? 0;
            if (row.Id <= 0 || row.Price <= 0 || row.DailyLimit < 0 || row.Limit < 0 || row.Mileage < 0 || row.VipGain < 0 ||
                uniformShop.Goods.ContainsKey(row.Id) || priceType != 6 &&
                    (priceType != 1 || row.War is null || row.War.StandardGoods != row.Id) ||
                (int?)row.ClientRow?["id"] != row.Id || (int?)row.ClientRow?["price"] != row.Price)
                throw new InvalidDataException("Invalid local shop redemption offer.");
            if (row.War is { } war && (war.Kind switch
                {
                    WarPaidKind.EpicDeluxe or WarPaidKind.LegendExtra => row.Primary.Type != 103 || war.Ability <= 0 || war.Group <= 0 ||
                        war.StandardGoods <= 0,
                    WarPaidKind.LegendChest => row.Primary.Type != 4 || row.Primary.Quantity <= 0,
                    _ => true,
                }))
                throw new InvalidDataException("Invalid war paid entitlement.");

            var selector = row.Primary.Type == 307;
            var candidates = selector ? source.PointSelectors.GetValueOrDefault(row.Primary.Value) : null;
            if (selector && (row.Primary.Quantity != 1 || candidates is not { Length: > 0 } ||
                candidates.Any(x => x.Type != 100 || !CanDeliver(x)) ||
                candidates.Select(x => x.Value).Distinct().Count() != candidates.Length)) continue;
            ShopReward[]? primary = row.Primary.Type switch
            {
                103 when row.Primary.Quantity == 1 => packages.Packages.GetValueOrDefault(row.Primary.Value),
                103 => null,
                307 => [],
                _ => [row.Primary],
            };
            if (primary is null || !selector && primary.Length == 0 || row.ResetType is not (0 or 1 or 2) ||
                row.ResetType == 1 && row.ResetValue is not (>= 1 and <= 28) ||
                row.ResetType == 2 && row.ResetValue is not (>= 1 and <= 7)) continue;
            var rewards = primary.Concat(row.Bonus).ToArray();
            bool CanDeliverOrderReward(ShopReward reward) =>
                row is { Primary.Type: 103, War: null }
                    ? (reward.Type != 100 || reward.Value != ShopPointItem.Id) &&
                        mailbox.SupportsPurchasedPackageReward(reward, row.Primary.Value)
                    : CanDeliver(reward);
            if (!rewards.All(reward => CanDeliverOrderReward(reward) ||
                    row.War is { Kind: WarPaidKind.EpicDeluxe or WarPaidKind.LegendExtra } &&
                    (reward.Type == 500 || reward.Type == 200 &&
                        packages.ShopHeroChoices.GetValueOrDefault(row.Primary.Value)?.ContainsKey(reward.Value) == true)) ||
                row.Timed.Any(x => x.Ends <= x.Starts || !CanDeliverOrderReward(x.Reward))) continue;
            // The already authorized local material offer carries forward
            // the daily ledger and its independent availability.
            var existingLocalOffer = row.Id == 241076;
            var offer = new ShopOffer(row.Id, priceType, 0, row.Price, 0,
                existingLocalOffer ? 0 : row.Starts, existingLocalOffer ? 0 : row.Ends, 0, 0,
                row.DailyLimit, row.Limit, row.ResetType, row.ResetValue, 0, row.Primary, candidates);
            offers.Add(row.Id, new(offer, row.Mileage, row.VipGain, rewards, row.Timed, row.War));
            var clientRow = row.ClientRow.DeepClone().AsObject();
            if (priceType == 6)
            {
                clientRow["pT"] = 100;
                clientRow["pID"] = ShopPointItem.Id;
            }
            clientRow["st"] = offer.Starts;
            clientRow["et"] = offer.Ends == 0 ? 4_102_412_400 : offer.Ends;
            clientRow["webLink"] = 0;
            rows.Add(row.Id, clientRow);
            if (!string.IsNullOrWhiteSpace(row.Name)) names.Add(row.Id, row.Name);
        }
        if (offers.Count == 0) throw new InvalidDataException("No local point products can be fulfilled.");
        return new(offers, rows, new PaidShopProgress(source.VipThresholds, source.MileageTiers,
            source.FirstPurchaseSelector, mailbox), names);

        bool CanDeliver(ShopReward reward) =>
            (reward.Type != 100 || reward.Value != ShopPointItem.Id) && inventory.CanResolve(reward);
    }

    internal JsonArray EpicGoods(JsonArray? source)
    {
        var rows = source?.DeepClone().AsArray() ?? new JsonArray();
        if (hidden is { Count: > 0 })
            foreach (var row in rows.OfType<JsonObject>())
                foreach (var field in new[] { "goodsID", "goodsID_IAP" })
                    if ((int?)row[field] is int goods && hidden.Contains(goods)) row[field] = 0;
        foreach (var (id, point) in Offers)
        {
            if (hidden?.Contains(id) == true || point.Offer.PriceType != 6 ||
                point.War is not { Kind: WarPaidKind.EpicDeluxe } deluxe) continue;
            var row = rows.OfType<JsonObject>().SingleOrDefault(entry => (int?)entry["eqgi"] == deluxe.Group);
            if (row is null)
            {
                row = new JsonObject
                {
                    ["eqgi"] = deluxe.Group,
                    ["goodsID"] = hidden?.Contains(deluxe.StandardGoods) == true ? 0 : deluxe.StandardGoods,
                };
                rows.Add(row);
            }
            row["goodsID_IAP"] = id;
        }
        return rows;
    }
}
