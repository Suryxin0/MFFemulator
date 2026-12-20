using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Characters;

public enum PopularityKind { RecentHero, OverallHero, UniformPurchase, UniformUpgrade, ComicCard, CustomGear, Iso8 }

public sealed record PopularityRow(int Id, int Place, decimal Rate);
public sealed record PopularityReceipt(long AccountId, string Key, string ValueJson);

public sealed class PopularityRanking(HigherGrowthContent heroes, HeroGrowthContent basic, UniformContent uniforms,
    UniformShopContent offers, ComicCardContent cards, SpecialEquipmentContent gear, Iso8Content iso8,
    HeroStrength strength)
{
    public const string HeroThresholdFragment = "heroPopularityThresholds";
    public const string TierReceipt = "higher:UpgradeHeroTier:";
    public const string TranscendReceipt = "heroAwakening:" + HeroAwakeningService.Transcend + ":";
    public const string PurchaseReceipt = "uniform:BuyGoods:";
    public const string UpgradeReceipt = "uniform:UpgradeCostume:";
    public const string UniformItemReceipt = "uniform:UseItem:";
    public const string CardAccountFragment = "accountInfo";

    private const long Day = 86_400;
    private readonly Dictionary<int, UniformRule> uniformsByItem = uniforms.Upgrades.Values.ToDictionary(row => row.Item);
    private readonly HashSet<int> goldUniforms = offers.Goods.Values.Where(row => row.PriceType == 2)
        .Select(row => row.Group).ToHashSet();
    private readonly HashSet<int> premiumCards = cards.Items.Values.Where(row => row.Grade > cards.MaxGrade)
        .Select(row => row.Group).ToHashSet();
    private readonly Dictionary<int, int> baseGear = gear.Items.Values
        .Where(row => row.Group != gear.OrdinaryGroup && row.Grade == 6)
        .ToDictionary(row => row.Group, row => row.Id);

    public static long DayStart(long now) => ShopService.ResetDay(now) - Day;

    public HashSet<(int Group, int Tier)> CaptureHeroThresholds(Account account) =>
        account.Characters.SelectMany(character =>
            heroes.Heroes.TryGetValue(character.CharacterId, out var form)
                ? Enumerable.Range(2, 3).Where(tier => Reached(form, character.Level, tier)).Select(tier => (form.Group, tier))
                : []).ToHashSet();

    public void RecordHeroThresholds(Account account, HashSet<(int Group, int Tier)> prior, long now)
    {
        var reached = CaptureHeroThresholds(account);
        reached.ExceptWith(prior);
        if (reached.Count == 0) return;
        if (AccountProgressFragments.Read(account, HeroThresholdFragment) is not JsonObject saved)
        {
            if (account.Progress.Any(row => row.Name == HeroThresholdFragment)) return;
            saved = [];
        }
        foreach (var (group, tier) in reached)
        {
            var key = FormattableString.Invariant($"{tier}:{group}");
            if (!saved.ContainsKey(key)) saved[key] = now;
        }
        AccountProgressFragments.Save(account, HeroThresholdFragment, saved);
    }

    public PopularityRow[] RankRecentHeroes(int tier, long dayStart, IEnumerable<AccountProgress> history,
        IEnumerable<PopularityReceipt> receipts)
    {
        var prefix = tier.ToString(CultureInfo.InvariantCulture) + ":";
        var qualified = new HashSet<(long Account, int Group)>();
        foreach (var progress in history)
        {
            if (JsonNode.Parse(progress.ValueJson) is not JsonObject entries) continue;
            foreach (var (key, value) in entries)
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal) &&
                    int.TryParse(key.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var group) &&
                    InPeriod(value, dayStart))
                    qualified.Add((progress.AccountId, group));
            }
        }
        foreach (var receipt in receipts)
        {
            var value = JsonNode.Parse(receipt.ValueJson) as JsonObject;
            if (!InPeriod(value?["now"], dayStart) || value?["hero"] is not JsonObject hero ||
                !heroes.Heroes.TryGetValue(Number(hero["id"]), out var form) || !Reached(form, (int)Number(hero["lv"]), tier))
                continue;
            // Older receipts prove a qualifying promotion to its recorded tier. A receipt
            // at a higher tier alone cannot date reaching any of the lower thresholds.
            if (form.Tier == tier || tier == 3 && receipt.Key.StartsWith(TranscendReceipt, StringComparison.Ordinal))
                qualified.Add((receipt.AccountId, form.Group));
        }
        return Rank(qualified.Select(row => row.Group));
    }

    public PopularityRow[] RankOverallHeroes(int tier, IEnumerable<AccountCharacter> roster) => Rank(
        roster.Where(character => heroes.Heroes.TryGetValue(character.CharacterId, out var form) &&
                Reached(form, character.Level, tier))
            .Select(character => (character.AccountId, heroes.Heroes[character.CharacterId].Group)).Distinct()
            .Select(row => row.Group));

    public PopularityRow[] RankUniforms(bool purchase, long dayStart, IEnumerable<PopularityReceipt> receipts) =>
        Rank(receipts.Select(receipt =>
        {
            var value = JsonNode.Parse(receipt.ValueJson) as JsonObject;
            if (!InPeriod(value?["now"], dayStart) || value?["desc"] is not JsonObject desc) return 0;
            if (purchase)
            {
                var goods = (int)Number(desc["goodsID"]);
                return offers.Goods.TryGetValue(goods, out var offer) && !goldUniforms.Contains(offer.Group) &&
                    desc["newCostume"] is JsonArray { Count: > 0 } ? uniforms.At(offer.Group, 1)?.Item ?? 0 : 0;
            }
            // An EXP item uses a nested "cos" response. Only actual promotions use
            // the top-level grade, and the original leaderboard displays the base item.
            return Number(desc["cosGrade"]) == 6 &&
                uniformsByItem.TryGetValue((int)Number(desc["cosID"]), out var rule) &&
                !goldUniforms.Contains(rule.Group) ? uniforms.At(rule.Group, 1)?.Item ?? 0 : 0;
        }));

    public PopularityRow[] RankCards(bool premium, IEnumerable<Account> accounts) =>
        Rank(accounts.SelectMany(account => CardGroups(account, premium)));

    public PopularityRow[] RankCustomGear(int group, IEnumerable<Account> accounts) =>
        Rank(strength.Rankings(accounts, group).Take(100).SelectMany(entry =>
            entry.Account.Characters.Where(hero => IsGroup(hero, group)).SelectMany(hero => CustomGear(hero, group))));

    public PopularityRow[] RankIso8(int group, IEnumerable<Account> accounts) =>
        Rank(accounts.SelectMany(account => account.Characters.Where(hero => IsGroup(hero, group))
            .Select(hero => EquippedIso8Set(account, hero))));

    private bool Reached(HigherHero form, int level, int tier) =>
        level >= 40 + tier * 10 && (form.Tier >= tier || tier == 3 && form.PotentialAwaken > 0) &&
        (basic.Summons.GetValueOrDefault(form.Group)?.NativeTier ?? 1) <= tier;

    private bool IsGroup(AccountCharacter hero, int group) =>
        heroes.Heroes.TryGetValue(hero.CharacterId, out var form) && form.Group == group;

    private IEnumerable<int> CardGroups(Account account, bool premium)
    {
        if (AccountProgressFragments.Read(account, CardAccountFragment) is not JsonObject profile ||
            profile["cardDeck"] is not JsonObject decks) yield break;
        var equipped = account.Items.Where(item => item.ItemType == ComicCardService.ItemType && item.Quantity == 1 &&
            Number((JsonNode.Parse(item.DetailsJson) as JsonObject)?["wear"]) == 1).ToDictionary(item => item.InstanceId);
        var counted = new HashSet<long>();
        var unlocked = Number(profile["numCardDecksPurchased"]) == 1 ? 2 : 1;
        for (var index = 1; index <= unlocked; index++)
        {
            if (decks[index.ToString(CultureInfo.InvariantCulture)] is not JsonArray slots) continue;
            foreach (var slot in slots)
            {
                var serial = Number(slot);
                if (equipped.TryGetValue(serial, out var item) && counted.Add(serial) &&
                    cards.Items.TryGetValue(item.ItemId, out var card) && premiumCards.Contains(card.Group) == premium)
                    yield return card.Group;
            }
        }
    }

    private IEnumerable<int> CustomGear(AccountCharacter hero, int group)
    {
        if ((JsonNode.Parse(hero.DetailsJson) as JsonObject)?["equipments"] is not JsonArray equipment) yield break;
        foreach (var slot in equipment.OfType<JsonObject>())
        {
            if (Number(slot["gid"]) == group && SpecialEquipmentService.IsSlot((int)Number(slot["type"])) &&
                gear.Items.TryGetValue((int)Number(slot["id"]), out var template))
                yield return baseGear.GetValueOrDefault(template.Group);
        }
    }

    private int EquippedIso8Set(Account account, AccountCharacter hero)
    {
        var details = JsonNode.Parse(hero.DetailsJson) as JsonObject;
        if (details?["isoDeckList"] is not JsonArray decks || Number(details["curIsoDeckNo"]) <= 0 ||
            decks.OfType<JsonObject>().FirstOrDefault(deck => Number(deck["no"]) == Number(details["curIsoDeckNo"])) is not { } selected ||
            selected["slots"] is not JsonValue slots || !slots.TryGetValue<string>(out var text)) return 0;
        var set = (int)Number(selected["setID"]);
        if (iso8.Set(set)?["item_types"] is not JsonArray { Count: > 0 } needed) return 0;
        var serials = text.Split(',').Select(field =>
            long.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var serial) ? serial : 0).ToHashSet();
        var worn = account.Items.Where(item => serials.Contains(item.InstanceId) && item.Quantity == 1 &&
                Iso8Service.IsIso8(item.ItemType) && Number((JsonNode.Parse(item.DetailsJson) as JsonObject)?["wear"]) == 1)
            .ToLookup(item => item.ItemType);
        return needed.GroupBy(Number).All(entry => worn[(int)entry.Key].Count() >= entry.Count()) ? set : 0;
    }

    private static bool InPeriod(JsonNode? value, long dayStart)
    {
        var time = Number(value);
        return time >= dayStart - 14 * Day && time < dayStart;
    }

    private static long Number(JsonNode? value) => value is JsonValue number && number.TryGetValue<long>(out var result)
        ? result : value is JsonValue integer && integer.TryGetValue<int>(out var small) ? small : 0;

    private static PopularityRow[] Rank(IEnumerable<int> selections)
    {
        var counts = selections.Where(id => id > 0).GroupBy(id => id)
            .Select(entry => (Id: entry.Key, Count: entry.LongCount())).ToArray();
        var total = counts.Sum(entry => entry.Count);
        return counts.OrderByDescending(entry => entry.Count).ThenBy(entry => entry.Id)
            .Select((entry, index) => new PopularityRow(entry.Id, index + 1, Math.Floor(1_000m * entry.Count / total) / 10))
            .ToArray();
    }
}
