using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Characters;
using MFFemulator.Game.CinematicBattle;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record ShopReward(int Type, int Value, int Quantity, int Highlight = 0, int Jackpot = 0, int Weight = 0);
public sealed record ShopOffer(int Id, int PriceType, int PriceItem, int Price, int SalePrice, long Starts, long Ends,
    long SaleStarts, long SaleEnds, int DailyLimit, int Limit, int ResetType, int ResetValue, int RequiredLevel,
    ShopReward Reward, IReadOnlyList<ShopReward>? Candidates = null, IReadOnlyDictionary<int, int>? VipPrices = null,
    IReadOnlyList<ShopReward>? Guaranteed = null, NativeHeroShopOffer? NativeHero = null, int AllianceShopLevel = 0,
    AllianceExperienceTerm? AllianceExperience = null, int FreeMode = 0, int FreeCooldownSeconds = 0,
    bool ArtifactDraw = false, ShopReward? BonusMail = null, int MaximumLevel = 0,
    ShopRelayStep? Relay = null, IReadOnlyList<ShopReward>? Package = null, ShopLoyalty? Loyalty = null,
    bool EventQuest = false)
{
    public int Quote(long now, int vipLevel)
    {
        var normal = SalePrice > 0 && SaleStarts < now && now < SaleEnds ? SalePrice : Price;
        return VipPrices?.TryGetValue(vipLevel, out var vip) == true ? Math.Min(vip, normal) : normal;
    }
    public bool IsOpen(long now) => Starts <= now && (Ends == 0 || now < Ends);
}

public sealed record ShopPurchase(int Goods, int Quantity, int? Selection, bool Free = false, int? Loyalty = null);
public sealed record TimedShopReward(long Starts, long Ends, ShopReward Reward);
public sealed record PointShopOffer(ShopOffer Offer, int Mileage, int VipGain, IReadOnlyList<ShopReward> Rewards,
    IReadOnlyList<TimedShopReward> Bonuses, WarPaidEntitlement? War = null, TermSubscription? Subscription = null,
    PassShopEntitlement? Pass = null)
{
    public IReadOnlyList<ShopReward> At(long now) =>
        Rewards.Concat(Bonuses.Where(x => x.Starts <= now && now < x.Ends).Select(x => x.Reward)).ToArray();
}
public sealed record ShopCount(int Goods, int Daily, int Limited, long AvailableAt, long NextFreeAt = 0);
public sealed record ShopHeroChanges(JsonArray Heroes, JsonObject? Agent, JsonArray? Squads, long? Representative);
public sealed record ShopPurchaseResult(int Goods, int Purchased, IReadOnlyList<ShopReward> Rewards,
    IReadOnlyList<AccountItem> Items, IReadOnlyList<ShopCount> Counts, ShopEmblemGrants? Emblems = null,
    bool UsedPoints = false, bool SelectionDeferred = false, bool CashBoxUpdated = false,
    JsonObject? TimedAbility = null, JsonArray? CinematicCostumes = null, NativeHeroShopGrant? Hero = null,
    bool Free = false, bool BonusMailed = false, ShopHeroChanges? HeroChanges = null, JarvisGrants? Chips = null,
    bool ProductMailed = false);

public sealed class ShopService(IHeroGrowthAccountStore accounts, IReadOnlyDictionary<int, ShopOffer> offers,
    ItemIndexContent items, RewardInventory inventory, EmblemService emblems,
    IReadOnlyDictionary<int, PointShopOffer> pointOffers, PaidShopProgress paidProgress, MailboxService mailbox,
    NativeHeroShop nativeHeroes, Func<int, int>? random = null, CinematicBattleContent? cinematic = null,
    UniformService? uniforms = null, IAllianceAccountStore? allianceAccounts = null, AllianceContent? allianceContent = null,
    CraftingHeroRewards? heroRewards = null, SwordService? swords = null, JarvisService? jarvis = null,
    SquadService? squads = null)
{
    private const string StateField = "shopPurchases";
    private static readonly TimeSpan ResetZone = TimeSpan.FromHours(9);
    private readonly Dictionary<int, ItemDefinition> definitions = items.Items.ToDictionary(x => x.ItemId);
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private readonly Dictionary<int, CinematicDeluxeOffer> cinematicOffers = cinematic?.DeluxeOffers.Values
        .ToDictionary(offer => offer.GoodsId) ?? [];
    private readonly Dictionary<int, TermSubscription> subscriptions = pointOffers.Values
        .Select(offer => offer.Subscription).OfType<TermSubscription>().ToDictionary(rule => rule.Ability);

    public IReadOnlyList<ShopCount> Counts(Account account, long now) =>
        Counts(AccountProgressFragments.Read(account, StateField)?.AsObject(), now);

    public Task<JsonObject?> ExecuteAsync(AccountSession session, string fingerprint, ShopPurchase request, int mileageGroup,
        Func<Account, ShopPurchaseResult, long, JsonObject> project, CancellationToken cancellationToken)
    {
        var pointOffer = pointOffers.GetValueOrDefault(request.Goods);
        var offer = pointOffer?.Offer ?? offers.GetValueOrDefault(request.Goods);
        if (offer is { AllianceShopLevel: > 0 })
            return allianceAccounts?.ExecuteAllianceAsync<JsonObject>(session,
                (account, directory, receipts, _, now, token) => BuyAsync(account, receipts, directory, now, token),
                cancellationToken) ?? Task.FromResult<JsonObject?>(null);

        return accounts.ExecuteGrowthAsync<JsonObject>(session,
            (account, receipts, now, token) => BuyAsync(account, receipts, null, now, token),
            cancellationToken);

        async Task<JsonObject?> BuyAsync(Account account, IHeroGrowthReceiptStore receipts,
            IAllianceDirectory? directory, long now, CancellationToken token)
        {
            var key = "shop:BuyGoods:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (await receipts.FindAsync(key, token) is { } saved)
            {
                var previous = JsonNode.Parse(saved.ValueJson)!.AsObject();
                if (offers.GetValueOrDefault(request.Goods) is { NativeHero: { } recruitment } direct &&
                    previous["desc"] is JsonObject bought)
                    return project(account, ReplayNativePurchase(account, direct.Id, recruitment, bought, now), now);
                if (pointOffer?.Pass is { } boughtPass && previous["desc"]?["purchaseCount"] is { } purchased)
                    return project(account, new(request.Goods, (int)purchased, [], [], Counts(account, now),
                        UsedPoints: true, TimedAbility: boughtPass.Current(account, now)), now);
                if (previous["desc"]?["fpi"] is JsonArray freeTimers)
                    AdvanceFreeTimers(freeTimers, Counts(account, now));
                if (offer?.Relay is not null && previous["desc"] is JsonObject relayResult)
                    relayResult["rgl"] = ShopRelayStep.Read(account);
                if (offer?.Loyalty is not null && previous["desc"] is JsonObject loyaltyResult)
                    loyaltyResult["pAd"] = ShopLoyalty.Read(account);
                if (offer?.Candidates?.Any(candidate => candidate.Type == 200 || jarvis?.IsChip(candidate.Value) == true) == true &&
                    previous["desc"] is JsonObject award)
                    RefreshDrawProjection(account, award, now);
                if (offer is { EventQuest: true } && previous["desc"] is JsonObject eventExchange)
                {
                    RefreshDrawProjection(account, eventExchange, now);
                    var counts = Counts(account, now);
                    var current = counts.SingleOrDefault(row => row.Goods == offer.Id);
                    if (current is not null) eventExchange["purchaseCount"] = current.Limited;
                    eventExchange["pll"] = new JsonArray(counts.Where(row => row.Limited > 0)
                        .Select(row => (JsonNode)new JsonObject { ["goodsID"] = row.Goods, ["cnt"] = row.Limited }).ToArray());
                }
                if (offer is { AllianceExperience: { } term } &&
                    AllianceExperienceTerm.Latest(account, term.Group) is { } latest &&
                    previous["desc"]?["newTermService"] is JsonArray { Count: 1 } notifications &&
                    notifications[0] is JsonObject notified &&
                    (long?)notified["newAbilityExpireTime"] < (long?)latest["expireTime"])
                {
                    // The stored transaction result remains immutable, while a late
                    // notification must not shorten the client's already extended term.
                    notified["newAbilityExpireTime"] = latest["expireTime"]!.DeepClone();
                }
                return previous;
            }
            if (offer is { AllianceShopLevel: > 0 } && (directory is null || allianceContent is null ||
                await directory.MembershipAsync(account.Id, token) is not { Role: not AllianceRole.Applicant } member ||
                await directory.FindAsync(member.AllianceId, token) is not { } alliance ||
                allianceContent.ShopLevel(alliance.ShopExperience) < offer.AllianceShopLevel)) return null;

            if (offer is null || Purchase(account, offer, request, now, pointOffer) is not { } result)
                return null;
            if (pointOffer is { Offer.PriceType: 6 })
            {
                paidProgress.Record(account, checked(pointOffer.VipGain * request.Quantity),
                    checked(pointOffer.Mileage * request.Quantity), mileageGroup, now);
                result = result with { UsedPoints = true };
            }
            var response = project(account, result, now);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }
    }

    private static void AdvanceFreeTimers(JsonArray response, IReadOnlyList<ShopCount> counts)
    {
        // The client consumes this entire timer list. A replay carries its original
        // purchase result, but must not reopen a claim that has since been renewed.
        foreach (var count in counts.Where(x => x.NextFreeAt > 0))
        {
            var previous = response.OfType<JsonObject>().SingleOrDefault(row => (int?)row["goodsID"] == count.Goods);
            if (previous is null)
                response.Add(new JsonObject { ["goodsID"] = count.Goods, ["nextTime"] = count.NextFreeAt });
            else if ((long?)previous["nextTime"] < count.NextFreeAt)
                previous["nextTime"] = count.NextFreeAt;
        }
    }

    public Task<JsonObject?> ClaimFirstPurchaseAsync(AccountSession session,
        Func<Account, ShopReward, long, JsonObject> project, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            const string key = "shop:GetFirstPurchaseReward";
            if (await receipts.FindAsync(key, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            if (paidProgress.ClaimFirstPurchase(account, now) is not { } reward) return null;
            var response = project(account, reward, now);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    public Task<JsonObject?> ClaimTermRewardAsync(AccountSession session, string fingerprint, IReadOnlyList<int> abilities,
        int? choice, Func<Account, IReadOnlyList<ShopReward>, IReadOnlyList<AccountItem>, long, JsonObject> project,
        CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "shop:GetTermServiceReward:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (await receipts.FindAsync(key, token) is { } saved)
            {
                var reply = JsonNode.Parse(saved.ValueJson)!.AsObject();
                var desc = reply["desc"]!.AsObject();
                desc["termServiceList"] = TermSubscription.Read(account);
                desc["ugi"] = CurrencyChanges.Project(account);
                RefreshItems(account, desc);
                return reply;
            }
            var terms = TermSubscription.Read(account);
            var rewards = new List<ShopReward>();
            var changed = new Dictionary<long, AccountItem>();
            foreach (var ability in abilities)
            {
                if (!subscriptions.TryGetValue(ability, out var subscription) ||
                    subscription.Claim(terms, choice, now) is not { } reward) return null;
                foreach (var item in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
                    changed[item.InstanceId] = item;
                rewards.Add(reward);
            }
            TermSubscription.Save(account, terms);
            var response = project(account, rewards, changed.Values.ToArray(), now);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    private void RefreshDrawProjection(Account account, JsonObject desc, long now)
    {
        desc["ugi"] = CurrencyChanges.Project(account);
        desc["coin"] = desc["ugi"]!["gcoin"]?.DeepClone();
        desc["energy"] = desc["ugi"]!["ge"]?.DeepClone();
        desc["maxEnergy"] = desc["ugi"]!["gmaxE"]?.DeepClone();
        desc["energyChargeTime"] = desc["ugi"]!["geCTime"]?.DeepClone();
        RefreshItems(account, desc);
        if (desc["newHeroList"] is JsonArray heroes)
        {
            var groups = heroes.Select(row => (int?)row?["gid"]).ToHashSet();
            desc["newHeroList"] = new JsonArray(account.Characters.Where(row =>
                groups.Contains((int?)JsonNode.Parse(row.DetailsJson)?["gid"]))
                .Select(row => (JsonNode?)HeroGrowthService.Snapshot(row)).ToArray());
            if (desc.ContainsKey("aro") && AccountProgressFragments.Read(account, "aro") is { } agent)
                desc["aro"] = agent;
            if (desc.ContainsKey("repHeroId"))
                desc["repHeroId"] = AccountProgressFragments.Read(account, "accountInfo")?["repHeroId"]?.DeepClone();
            if (desc["updateSquadList"] is JsonArray rows && squads?.Project(account, now) is { } current)
            {
                var ids = rows.Select(row => (int?)row?["squadID"]).ToHashSet();
                desc["updateSquadList"] = new JsonArray(current.Where(row => ids.Contains((int?)row?["squadID"]))
                    .Select(row => row?.DeepClone()).ToArray());
            }
        }
        if (desc["attachTeamBuffList"] is JsonArray chips &&
            JarvisService.SavedState(account)?["teamBuffItemList"] is JsonArray savedChips)
        {
            var ids = chips.Select(row => (int?)row?["id"]).ToHashSet();
            desc["attachTeamBuffList"] = new JsonArray(savedChips.Where(row => ids.Contains((int?)row?["id"]))
                .Select(row => row?.DeepClone()).ToArray());
        }
    }

    private static void RefreshItems(Account account, JsonObject desc)
    {
        if (desc["updateItemList"] is not JsonArray recorded) return;
        var items = account.Items.ToDictionary(item => item.InstanceId);
        desc["updateItemList"] = new JsonArray(recorded.OfType<JsonObject>().Select(row =>
        {
            if ((long?)row["isn"] is { } serial && items.TryGetValue(serial, out var item))
                return (JsonNode?)InventoryChanges.ProjectItem(item);
            var removed = row.DeepClone().AsObject();
            removed["qty"] = 0;
            return removed;
        }).ToArray());
    }

    private ShopPurchaseResult ReplayNativePurchase(Account account, int goods, NativeHeroShopOffer recruitment,
        JsonObject bought, long now)
    {
        var recorded = bought["attachedItemList"]!.AsArray().Single()!;
        var reward = new ShopReward((int)recorded["type"]!, (int)recorded["value"]!, (int)recorded["qty"]!);
        var serials = bought["updateItemList"]!.AsArray().Select(item => (long)item!["isn"]!).ToHashSet();
        var changed = account.Items.Where(item => serials.Contains(item.InstanceId)).ToArray();
        var hero = reward.Type == 200 ? nativeHeroes.Project(account, recruitment, now) : null;
        return new(goods, (int)bought["purchaseCount"]!, [reward], changed, Counts(account, now), Hero: hero);
    }

    private ShopPurchaseResult? Purchase(Account account, ShopOffer offer, ShopPurchase request, long now,
        PointShopOffer? pointOffer = null)
    {
        if (!offer.IsOpen(now) || request.Quantity <= 0) return null;
        var entitlement = pointOffer?.War;
        var subscription = pointOffer?.Subscription;
        var pass = pointOffer?.Pass;
        var deluxe = cinematicOffers.GetValueOrDefault(offer.Id);
        var recruitment = offer.NativeHero;
        if (deluxe is not null && WarPaidEntitlement.OwnsAbility(account, deluxe.AbilityId, now)) return null;
        if (entitlement is not null && (request.Quantity != 1 || !entitlement.CanPurchase(account, now) ||
                MailboxService.HasPendingPaidGoods(account, offer.Id, now, entitlement))) return null;
        if (subscription is not null && (request.Quantity != 1 || !subscription.CanPurchase(account, now))) return null;
        if (pass is not null && (request.Quantity != 1 || !pass.CanPurchase(account, now))) return null;
        var pointRewards = pointOffer?.At(now);
        var profile = AccountProgressFragments.Read(account, "accountInfo")!.AsObject();
        var shieldLevel = (int?)profile["sLv"] ?? 0;
        if (shieldLevel < offer.RequiredLevel || offer.MaximumLevel > 0 && shieldLevel > offer.MaximumLevel) return null;

        var state = AccountProgressFragments.Read(account, StateField)?.AsObject() ?? new JsonObject();
        var id = offer.Id.ToString(CultureInfo.InvariantCulture);
        var entry = state[id]?.AsObject() ?? new JsonObject();
        var day = ResetDay(now);
        var period = PeriodEnd(offer, now);
        var daily = CurrentCount(entry, "dayEnd", "daily", day);
        var limited = CurrentCount(entry, "periodEnd", "limited", period);
        var count = request.Quantity;
        if (offer.Relay is { } relay && (count != 1 || !relay.CanBuy(account))) return null;
        if (request.Loyalty is { } loyaltyId && offer.Loyalty?.Id != loyaltyId) return null;
        if (offer.DailyLimit > 0 && count > offer.DailyLimit - daily ||
            offer.Limit > 0 && count > offer.Limit - limited) return null;
        var free = request.Free;
        if (free && (offer.FreeMode == 0 || count != 1 || (long?)entry["nextFreeAt"] > now) ||
            !free && offer.FreeMode == 2)
            return null;

        // A selector's chosen reward is tied to this product's current pool.
        var deferSelection = offer.Reward.Type == 307 && request.Selection is null;
        var selected = offer.Reward.Type == 307
            ? offer.Candidates!.SingleOrDefault(x => x.Value == request.Selection) : offer.Reward;
        if (!deferSelection && selected is null || offer.Reward.Type != 307 && request.Selection is not null) return null;
        var changed = new Dictionary<long, AccountItem>();
        if (pointOffer is { Offer.PriceType: 6 })
        {
            if (!ShopPoints.TrySpend(account, checked((long)offer.Price * count))) return null;
        }
        else if (!free)
        {
            var vipLevel = (int?)AccountProgressFragments.Read(account, "vip")?["level"] ?? 0;
            if (!Spend(account, profile, offer, checked((long)offer.Quote(now, vipLevel) * count), changed)) return null;
        }

        var rewards = new List<ShopReward>();
        var reserveChest = entitlement?.Kind == WarPaidKind.LegendChest;
        if (reserveChest)
        {
            WarPaidEntitlement.ReserveChest(account);
            entitlement = entitlement! with { ChestReserved = true };
        }
        var productContents = offer.Package ?? (offer.Reward.Type == 103 || entitlement is not null ? pointRewards : null);
        if (deferSelection)
            for (var copy = 0; copy < count; copy++)
                mailbox.QueueShopChoice(account, offer.Reward.Value, offer.Candidates!, now);
        if (productContents is not null)
        {
            var primary = offer.Package is not null ? offer.Reward with { Type = 103 } : offer.Reward;
            if (subscription?.HasRenewalReward(account, now) == true)
                productContents = productContents.Append(subscription.RenewalReward).ToArray();
            for (var copy = 0; copy < count; copy++)
                mailbox.QueuePaidGoods(account, offer.Id, primary, productContents, now, entitlement, subscription?.Activation);
        }
        else if (pointRewards is not null)
        {
            if (offer.Reward.Type == 307 && selected is not null) rewards.AddRange(inventory.Resolve(selected, count, draw));
            foreach (var reward in pointRewards) rewards.AddRange(inventory.Resolve(reward, count, draw));
        }
        else if (selected?.Type == 300)
        {
            _ = checked(count * (selected.Quantity + (offer.Guaranteed is null ? 0 : 1)));
            var loyalty = offer.Loyalty;
            var loyaltyCount = loyalty?.Count(account) ?? 0;
            for (var pack = 0; pack < count; pack++)
            {
                var first = rewards.Count;
                if (loyalty is not null && offer.Guaranteed is { } standard) rewards.Add(Roll(standard));
                for (var i = 0; i < selected.Quantity; i++)
                    rewards.Add(Roll(i == 0 && loyalty is not null && loyaltyCount >= loyalty.Threshold
                        ? loyalty.Preferred : offer.Candidates!));
                if (loyalty is null && offer.Guaranteed is { } guaranteed) rewards.Add(Roll(guaranteed));
                if (loyalty is not null) loyaltyCount = loyalty.Advance(loyaltyCount, rewards.Skip(first));
            }
            loyalty?.Record(account, loyaltyCount);
        }
        else if (deluxe is not null) rewards.AddRange(deluxe.Contents);
        else if (recruitment is not null) rewards.Add(nativeHeroes.PurchaseReward(account, recruitment));
        else if (selected is not null) rewards.Add(selected with { Quantity = checked(selected.Quantity * count) });
        var emblemRewards = new List<ShopReward>();
        var costumes = deluxe is null ? null : new JsonArray();
        var newHeroes = new Dictionary<int, JsonObject>();
        var changedSquads = new Dictionary<int, JsonNode>();
        JsonObject? agent = null;
        long? representative = null;
        var chipRewards = new List<(MailReward, JsonObject?)>();
        var term = pass?.Activate(account, now);
        NativeHeroShopGrant? hero = null;
        for (var index = 0; index < rewards.Count; index++)
        {
            var reward = rewards[index];
            if (deluxe is not null && reward.Type == 500)
                term = WarPaidEntitlement.ActivateAbility(account, deluxe.AbilityId, 2, now);
            else if (offer.AllianceExperience is { } benefit && reward.Type == 500)
                term = benefit.Extend(account, now, reward.Quantity);
            else if (recruitment is not null && reward.Type == 200)
                hero = nativeHeroes.Grant(account, recruitment, now);
            else if (reward.Type == 200)
            {
                if (heroRewards?.Grant(account, offer.Reward.Value, reward.Value, now) is not { } grant)
                    return null;
                if (grant.Hero is { } acquired)
                {
                    newHeroes[(int)acquired["gid"]!] = acquired;
                    agent = grant.Agent ?? agent;
                    representative = grant.Representative ?? representative;
                    if (grant.SquadProgress is { } squads)
                        foreach (var squad in squads.OfType<JsonObject>())
                            changedSquads[(int)squad["squadID"]!] = squad.DeepClone();
                }
                else
                {
                    reward = reward with { Type = grant.Reward.Type, Value = grant.Reward.Value, Quantity = grant.Reward.Quantity };
                    rewards[index] = reward;
                    foreach (var item in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
                        changed[item.InstanceId] = item;
                }
            }
            else if (reward.Type == 13 && swords is not null)
            {
                foreach (var item in swords.GrantPick(account, reward.Value, reward.Quantity))
                    changed[item.InstanceId] = item;
            }
            else if (reward.Type == 700 && uniforms is not null)
            {
                if (uniforms.GrantReward(account, reward.Value, now) is { } uniform)
                    (costumes ??= new JsonArray()).Add(uniform);
            }
            else if (reward.Type == 100 && emblems.IsEmblem(reward.Value))
                emblemRewards.Add(reward);
            else if (reward.Type == 100 && jarvis?.IsChip(reward.Value) == true)
                chipRewards.Add((new MailReward(reward.Type, reward.Value, reward.Quantity), null));
            else if (offer.EventQuest && reward.Type == 100 && !inventory.CanAdd(reward.Value) &&
                inventory.InventoryContainer(reward.Value) is { } container)
            {
                foreach (var item in inventory.GrantContainer(account, container, reward.Quantity))
                    changed[item.InstanceId] = item;
            }
            else
                foreach (var item in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
                    changed[item.InstanceId] = item;
        }
        var emblemResult = emblemRewards.Count == 0 ? null : emblems.GrantShopRewards(account, emblemRewards, now);
        if (emblemResult is not null)
            foreach (var item in emblemResult.Items) changed[item.InstanceId] = item;
        var chipResult = chipRewards.Count == 0 ? null : jarvis!.GrantRewards(account, chipRewards);
        if (chipResult is not null)
            foreach (var item in chipResult.Items) changed[item.InstanceId] = item;
        var heroChanges = newHeroes.Count == 0 ? null : new ShopHeroChanges(
            new JsonArray(newHeroes.Values.ToArray<JsonNode?>()), agent,
            changedSquads.Count == 0 ? null : new JsonArray(changedSquads.Values.ToArray<JsonNode?>()), representative);
        if (offer.BonusMail is { } bonus)
        {
            const int shopBonus = 13;
            const int bonusLifetimeSeconds = 60 * 24 * 60 * 60;
            for (var copy = 0; copy < count; copy++)
                mailbox.QueueNormal(account, shopBonus, now, checked(now + bonusLifetimeSeconds),
                    new MailReward(bonus.Type, bonus.Value, bonus.Quantity));
        }

        var total = checked(((int?)entry["total"] ?? 0) + count);
        entry["total"] = total;
        if (offer.DailyLimit > 0)
        {
            entry["daily"] = checked(daily + count);
            entry["dayEnd"] = day;
        }
        if (offer.Limit > 0)
        {
            entry["limited"] = checked(limited + count);
            entry["periodEnd"] = period;
        }
        if (free && offer.FreeCooldownSeconds > 0)
            entry["nextFreeAt"] = checked(now + offer.FreeCooldownSeconds);
        if (state[id] is null) state[id] = entry;
        AccountProgressFragments.Save(account, StateField, state);
        offer.Relay?.Record(account, offer.Id);
        return new ShopPurchaseResult(offer.Id, offer.Limit > 0 ? limited + count : total,
            rewards, changed.Values.ToArray(), Counts(state, now), emblemResult, SelectionDeferred: deferSelection,
            CashBoxUpdated: reserveChest, TimedAbility: term, CinematicCostumes: costumes, Hero: hero,
            Free: free, BonusMailed: offer.BonusMail is not null, HeroChanges: heroChanges, Chips: chipResult,
            ProductMailed: offer.Package is not null || subscription is not null);
    }

    private bool Spend(Account account, JsonObject profile, ShopOffer offer, long cost,
        Dictionary<long, AccountItem> changed)
    {
        switch (offer.PriceType)
        {
            case 1:
                return CurrencyChanges.TrySpendCrystals(account, cost);
            case 2:
                if (account.Balances.Single(x => x.Resource == "gcoin").Amount < cost) return false;
                CurrencyChanges.Spend(account, "gcoin", cost);
                return true;
            case 3 or 5:
                var field = offer.PriceType == 3 ? "friendshipPoint" : "chaoticStone";
                if ((long?)profile[field] is not { } points || points < cost) return false;
                profile[field] = points - cost;
                AccountProgressFragments.Save(account, "accountInfo", profile);
                return true;
            case 100:
                var type = definitions[offer.PriceItem].ItemType;
                var stacks = account.Items.Where(x => x.ItemId == offer.PriceItem && x.ItemType == type && x.Quantity > 0)
                    .OrderBy(x => x.InstanceId).ToArray();
                if (stacks.Sum(x => x.Quantity) < cost) return false;
                foreach (var stack in stacks)
                {
                    if (cost == 0) break;
                    var used = Math.Min(cost, stack.Quantity);
                    InventoryChanges.Consume(account, stack, used);
                    changed[stack.InstanceId] = stack;
                    cost -= used;
                }
                return true;
            default:
                throw new InvalidDataException("Unsupported shop price type.");
        }
    }

    private ShopReward Roll(IReadOnlyList<ShopReward> candidates)
    {
        var roll = draw(candidates.Sum(reward => reward.Weight));
        foreach (var reward in candidates)
        {
            roll -= reward.Weight;
            if (roll < 0) return reward;
        }
        throw new InvalidDataException("Shop probabilities do not cover the draw.");
    }

    private IReadOnlyList<ShopCount> Counts(JsonObject? state, long now)
    {
        if (state is null) return [];
        var day = ResetDay(now);
        var result = new List<ShopCount>();
        foreach (var (key, raw) in state)
        {
            if (!int.TryParse(key, CultureInfo.InvariantCulture, out var id) || raw is not JsonObject entry) continue;
            var offer = offers.GetValueOrDefault(id) ?? pointOffers.GetValueOrDefault(id)?.Offer;
            if (offer is null) continue;
            var period = PeriodEnd(offer, now);
            var daily = offer.DailyLimit > 0 ? CurrentCount(entry, "dayEnd", "daily", day) : 0;
            var limited = offer.Limit > 0 ? CurrentCount(entry, "periodEnd", "limited", period) : 0;
            var nextFreeAt = (long?)entry["nextFreeAt"] ?? 0;
            if (daily != 0 || limited != 0 || nextFreeAt != 0)
                result.Add(new(id, daily, limited, period != 0 && limited >= offer.Limit ? period : 0, nextFreeAt));
        }
        return result.OrderBy(x => x.Goods).ToArray();
    }

    private static int CurrentCount(JsonObject entry, string period, string count, long until) =>
        (long?)entry[period] == until ? (int?)entry[count] ?? 0 : 0;

    internal static long ResetDay(long now) => Timestamp(LocalDate(now).AddDays(1));

    internal static long EndOfMonth(long now)
    {
        var date = LocalDate(now);
        return Timestamp(new DateTime(date.Year, date.Month, 1).AddMonths(1));
    }

    private static long PeriodEnd(ShopOffer offer, long now)
    {
        if (offer.ResetType == 0) return 0;
        var date = LocalDate(now);
        if (offer.ResetType == 2)
        {
            var days = (offer.ResetValue - (int)date.DayOfWeek + 5) % 7 + 1;
            return Timestamp(date.AddDays(days));
        }
        var boundary = new DateTime(date.Year, date.Month, offer.ResetValue);
        return Timestamp(date < boundary ? boundary : boundary.AddMonths(1));
    }

    private static DateTime LocalDate(long now) => DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(ResetZone).Date;
    private static long Timestamp(DateTime date) => new DateTimeOffset(date, ResetZone).ToUnixTimeSeconds();
}
