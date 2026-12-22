using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Server.Protocol;

namespace MFFemulator.Server.Catalog;

public sealed record ShopGoodsEdit(bool? Listed = null, ShopReward[]? Contents = null);

public sealed record ShopConfigurationState(
    int SchemaVersion, string Revision, string ClientVersion, string BundleSha256, string SourceShopVersion,
    Dictionary<int, ShopGoodsEdit> Goods);

public sealed record ShopConfigurationEntry(int Id, int Category, int RewardType, int RewardId, int Quantity,
    string Name, string Icon, long Starts, long Ends, bool RequiresListing, IReadOnlyList<ShopReward>? Package,
    IReadOnlyList<TimedShopReward> Bonuses)
{
    public bool IsOpen(long now) => !RequiresListing && Starts <= now && (Ends == 0 || now < Ends);
}

public sealed class LocalShopConfiguration
{
    public const string FileName = "shop-overrides.json";
    public const int DispatchCategory = -1;
    private const int Schema = 1;
    private const long OpenEnd = 4_102_412_400;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
    };

    private readonly string path;
    private readonly string clientVersion;
    private readonly string bundleSha256;
    private readonly string sourceShopVersion;
    private readonly MailboxService mailbox;
    private readonly IReadOnlyDictionary<int, PointShopOffer> defaultPointOffers;
    private readonly IReadOnlyDictionary<int, string> pointNames;
    private readonly IReadOnlyDictionary<int, string> itemNames;
    private readonly IReadOnlySet<int> draftGoods;
    private readonly object gate = new();

    public LocalShopConfiguration(string dataDirectory, ShopCatalog defaults, UniformShopContent uniforms,
        ShopRedemptionContent points, ItemIndexContent items, MailboxService mailbox, WarContent war, RewardInventory inventory)
    {
        path = Path.Combine(dataDirectory, FileName);
        clientVersion = items.ClientVersion;
        bundleSha256 = items.Source.BundleSha256;
        sourceShopVersion = uniforms.ShopVersion;
        this.mailbox = mailbox;
        defaultPointOffers = points.Offers;
        pointNames = points.Names;
        itemNames = items.Items.ToDictionary(item => item.ItemId, item => item.NameZh);
        draftGoods = defaults.RequiresListing;
        var rows = defaults.ListingRows.ToDictionary(entry => entry.Key,
            entry => Describe(entry.Value, defaults.Offers.GetValueOrDefault(entry.Key)));
        foreach (var goods in war.StoreGoods.SelectMany(group => group).Where(goods => inventory.CanGrantFixed(100, goods.Item)))
        {
            var name = RewardName(new ShopReward(100, goods.Item, goods.Quantity));
            rows.Add(goods.Id, new ShopConfigurationEntry(goods.Id, DispatchCategory, 100, goods.Item,
                goods.Quantity, name, goods.Special ? "派遣特殊槽" : "派遣普通槽", 0, 0, false, null, []));
        }
        Entries = rows;
        Active = Read();
        var listings = Active.Goods.Where(entry => entry.Value.Listed.HasValue && defaults.ListingRows.ContainsKey(entry.Key))
            .ToDictionary(entry => entry.Key, entry => entry.Value.Listed!.Value);
        var packageContents = Active.Goods.Where(entry => entry.Value.Contents is not null &&
            defaults.Offers.GetValueOrDefault(entry.Key)?.Package is not null)
            .ToDictionary(entry => entry.Key, entry => entry.Value.Contents!);
        Catalog = defaults.WithManagement(listings, packageContents);
        Uniforms = listings.Count == 0 ? uniforms : new UniformShopContent(uniforms.ShopVersion,
            uniforms.Goods.ToDictionary(entry => entry.Key, entry =>
                listings.TryGetValue(entry.Key, out var listed)
                    ? entry.Value with { Starts = listed ? 0 : long.MaxValue, Ends = 0 }
                    : entry.Value), uniforms.SourceSha256);
        Redemption = Active.Goods.Count == 0 ? points : points.WithManagement(
            points.Offers.ToDictionary(entry => entry.Key, entry => Adjust(entry.Value)),
            listings.Where(entry => !entry.Value).Select(entry => entry.Key).ToHashSet());
    }

    public IReadOnlyDictionary<int, ShopConfigurationEntry> Entries { get; }
    public ShopConfigurationState Active { get; }
    public ShopCatalog Catalog { get; }
    public UniformShopContent Uniforms { get; }
    public ShopRedemptionContent Redemption { get; }

    public bool IsDispatchListed(int id) => Active.Goods.GetValueOrDefault(id)?.Listed != false;

    public ShopConfigurationState Pending()
    {
        lock (gate) return Read();
    }

    public void SetListing(int id, string revision, bool? listed) =>
        Change(id, revision, edit => edit with { Listed = listed });

    public void SetContents(int id, string revision, IReadOnlyList<ShopReward>? contents)
    {
        if (!Entries.TryGetValue(id, out var entry) || entry.Package is null)
            throw new ArgumentException("该商品没有可编辑的组合包。");
        var originalLines = entry.Package.GroupBy(line => (line.Type, line.Value))
            .ToDictionary(group => group.Key, group => new Queue<ShopReward>(group));
        var recipes = contents?.Select(line =>
        {
            return originalLines.TryGetValue((line.Type, line.Value), out var matching) && matching.TryDequeue(out var original)
                ? original with { Quantity = line.Quantity } : line;
        }).ToArray();
        if (recipes is not null && recipes.SequenceEqual(entry.Package)) recipes = null;
        Change(id, revision, edit => edit with { Contents = recipes });
    }

    public string RewardName(ShopReward line) => line.Type switch
    {
        2 => "体力",
        3 => "金币",
        4 => "水晶",
        28 => "助燃点",
        100 => itemNames.GetValueOrDefault(line.Value, $"物品 #{line.Value}"),
        103 => $"组合包 #{line.Value}",
        200 => $"英雄奖励 #{line.Value}",
        300 => $"随机补给 #{line.Value}",
        307 => $"自选奖励 #{line.Value}",
        500 => $"玩法权益 #{line.Value}",
        700 => itemNames.GetValueOrDefault(line.Value, $"制服 #{line.Value}"),
        999 => "神盾局经验",
        _ => $"类型 {line.Type} / #{line.Value}",
    };

    internal static ShopOffer WithListing(ShopOffer offer, bool listed) =>
        offer with { Starts = listed ? 0 : long.MaxValue, Ends = 0 };

    internal static JsonObject ListedRow(JsonObject row)
    {
        var listed = row.DeepClone().AsObject();
        listed["st"] = 0;
        listed["et"] = OpenEnd;
        listed["vis"] = true;
        return listed;
    }

    private ShopConfigurationEntry Describe(JsonObject row, ShopOffer? regularOffer)
    {
        var id = (int)row["id"]!;
        var reward = new ShopReward((int)row["gT"]!, (int)row["gV"]!, (int)row["gQ"]!);
        var point = defaultPointOffers.GetValueOrDefault(id);
        return new(id, (int)row["cate"]!, reward.Type, reward.Value, reward.Quantity,
            pointNames.GetValueOrDefault(id, RewardName(reward)), (string?)row["icon"] ?? "",
            (long?)row["st"] ?? 0, (long?)row["et"] ?? 0, draftGoods.Contains(id),
            regularOffer?.Package ?? (reward.Type == 103 ? point?.Rewards : null), point?.Bonuses ?? []);
    }

    private PointShopOffer Adjust(PointShopOffer original)
    {
        if (!Active.Goods.TryGetValue(original.Offer.Id, out var edit)) return original;
        return original with
        {
            Offer = edit.Listed is { } listed ? WithListing(original.Offer, listed) : original.Offer,
            Rewards = edit.Contents ?? original.Rewards,
        };
    }

    private ShopConfigurationState Read()
    {
        try
        {
            using var stream = File.OpenRead(path);
            var settings = JsonSerializer.Deserialize<ShopConfigurationState>(stream, Json)
                ?? throw new InvalidDataException($"{FileName}: expected an object.");
            if (settings.SchemaVersion != Schema || settings.Goods is null || !Guid.TryParseExact(settings.Revision, "N", out _))
                throw new InvalidDataException($"{FileName}: invalid schema, revision or goods.");
            if (settings.Goods.Count != 0 && (settings.ClientVersion != clientVersion ||
                settings.BundleSha256 != bundleSha256 || settings.SourceShopVersion != sourceShopVersion))
                throw new InvalidDataException($"{FileName}: catalog sources changed. Review configured goods and package lines.");
            foreach (var (id, edit) in settings.Goods)
            {
                if (draftGoods.Contains(id) && !Entries.ContainsKey(id) && edit is { Contents: null }) continue;
                Validate(id, edit);
            }
            return settings;
        }
        catch (FileNotFoundException)
        {
            return new(Schema, Guid.Empty.ToString("N"), clientVersion, bundleSha256, sourceShopVersion, []);
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"{FileName}: {error.Message}", error);
        }
    }

    private void Change(int id, string revision, Func<ShopGoodsEdit, ShopGoodsEdit> change)
    {
        lock (gate)
        {
            var previous = Read();
            if (revision != previous.Revision) throw new InvalidOperationException("配置已更新，请检查页面后重新保存。");
            var edit = change(previous.Goods.GetValueOrDefault(id) ?? new());
            Validate(id, edit);
            if (edit is { Listed: null, Contents: null }) previous.Goods.Remove(id);
            else previous.Goods[id] = edit;
            var next = new ShopConfigurationState(Schema, Guid.NewGuid().ToString("N"), clientVersion, bundleSha256, sourceShopVersion,
                previous.Goods.OrderBy(entry => entry.Key).ToDictionary());
            var temp = $"{path}.{next.Revision}.tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    JsonSerializer.Serialize(stream, next, Json);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }

    private void Validate(int id, ShopGoodsEdit? edit)
    {
        if (!Entries.TryGetValue(id, out var entry) || edit is null)
            throw new ArgumentException($"商品 #{id} 不在当前可交付目录中。");
        if (edit.Contents is not { } lines) return;
        if (entry.Package is null || lines.Length == 0)
            throw new ArgumentException($"商品 #{id} 需要至少一条有效组合包内容。");
        var offer = defaultPointOffers.GetValueOrDefault(id);
        bool IsEntitlementLine(ShopReward? line) => offer?.War is not null && line?.Type is 200 or 500 ||
            offer?.Subscription is not null && line?.Type == 500;
        if (!lines.Where(IsEntitlementLine).SequenceEqual(entry.Package.Where(IsEntitlementLine)))
            throw new ArgumentException("该组合包的玩法权益或英雄选择器需保留原条目和数量。");
        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            if (line is null || line.Quantity <= 0 || line.Value < 0 || line.Type == 100 && line.Value == ShopPointItem.Id ||
                !IsEntitlementLine(line) && !mailbox.SupportsPurchasedPackageReward(line, entry.RewardId))
                throw new ArgumentException($"商品 #{id} 的组合包第 {index + 1} 项无法按邮箱商品发放。");
        }
    }
}
