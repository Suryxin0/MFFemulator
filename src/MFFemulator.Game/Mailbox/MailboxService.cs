using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed record MailReward(int Type, int Value, int Quantity, int Highlight = 0, int Jackpot = 0);
public sealed record ReceiveMail(long Number, int? Choice, int ChoiceKind);
public sealed record ReceiveNormalMail(bool IncludeEnergy);
public sealed record MailClaim(IReadOnlyList<long> Numbers, IReadOnlyList<MailReward> Rewards,
    IReadOnlyList<AccountItem> UpdatedItems, int PendingCount, MailReward? SentReward = null,
    JsonObject? Hero = null, JsonObject? Agent = null, JsonArray? SquadProgress = null, long? Representative = null,
    int? PackageId = null, IReadOnlyList<MailReward>? PostedRewards = null, WarPaidKind? Activated = null,
    int? ActivatedAbility = null, LegendExtraClaim? LegendExtras = null, ShopEmblemGrants? Emblems = null,
    JarvisGrants? Jarvis = null, JsonArray? Costumes = null, JsonObject? Subscription = null);

internal sealed record MailRewardGrant(IReadOnlyList<MailReward> Rewards, IReadOnlyList<AccountItem> Items,
    JsonArray? Costumes, JsonArray? SquadProgress, ShopEmblemGrants? Emblems, JarvisGrants? Jarvis);

public sealed class MailboxService(IHeroGrowthAccountStore accounts, EmblemContent emblems,
    MailboxContent content, RewardInventory inventory, EmblemService emblemService, CraftingHeroRewards? craftingHeroes = null,
    JarvisService? jarvis = null, SwordService? swords = null, UniformService? uniforms = null, SquadService? squads = null)
{
    private const string Messages = "mailboxMessages";
    private const string EmblemChoices = "emblemCollectionChoices";
    private const string Sequence = "mailboxSequence";
    private const string EquipmentSnapshot = "equipmentSnapshot";
    private const string Subscription = "subscription";
    private const string SubscriptionReceipt = "subscriptionReceiptAbility";
    private const string NestedContents = "nestedContents";
    private const long FirstNumber = 7_000_000_000_000_000_000;

    public static JsonArray List(Account account, long now) =>
        new(Open(Read(account, Messages), now).Concat(Read(account, EmblemChoices).OfType<JsonObject>())
            .Select(x =>
            {
                var projected = x.DeepClone().AsObject();
                projected.Remove("heroPool");
                projected.Remove("heroPackage");
                projected.Remove("shopChoices");
                projected.Remove("paidContents");
                projected.Remove("warEntitlement");
                projected.Remove(Subscription);
                projected.Remove(EquipmentSnapshot);
                projected.Remove(NestedContents);
                return (JsonNode)projected;
            }).ToArray());

    public static int Count(Account account, long now) =>
        Open(Read(account, Messages), now).Count() + Read(account, EmblemChoices).Count;

    public long QueueNormal(Account account, int source, long sent, long expires, MailReward reward)
    {
        if (!CanGrant(reward))
            throw new InvalidDataException("Mailbox producer supplied an unsupported reward.");
        return Queue(account, source, sent, expires, reward);
    }

    internal bool SupportsNormalItem(int id) => CanGrant(new MailReward(100, id, 1));

    internal long QueueEquipment(Account account, long now, int itemId, int quantity, JsonObject details) =>
        Queue(account, 1, now, int.MaxValue, new MailReward(100, itemId, quantity), equipment: details);

    internal long QueueCopies(Account account, long now, MailReward attachment, int copies,
        IReadOnlyList<ShopReward>? packageContents = null)
    {
        var batch = new MailBatch(account, Read(account, Messages));
        var snapshot = packageContents is null ? null : JsonSerializer.SerializeToNode(packageContents);
        var nestedContents = packageContents is null ? null : SnapshotNestedPackages(packageContents);
        var source = snapshot is null ? 1 : 30;
        long first = 0;
        for (var copy = 0; copy < copies; copy++)
        {
            var number = batch.Add(source, now, int.MaxValue, attachment, paidContents: snapshot, nestedContents: nestedContents);
            if (copy == 0) first = number;
        }
        batch.Save();
        return first;
    }

    public long QueueItemSelector(Account account, int source, long sent, long expires, int pool)
    {
        if (!SupportsItemSelector(pool))
            throw new InvalidDataException("Mailbox producer supplied an unsupported item selector.");
        return Queue(account, source, sent, expires, new MailReward(307, pool, 1));
    }

    internal long QueueSelector(Account account, int pool, long now)
    {
        if (!SupportsSelector(pool))
            throw new InvalidDataException("Mailbox producer supplied an unsupported selector.");
        return Queue(account, 1, now, int.MaxValue, new MailReward(307, pool, 1));
    }

    internal bool SupportsShopReward(MailReward reward) => reward.Type switch
    {
        300 => reward.Quantity == 1 && SupportsRandomPool(reward.Value),
        307 => reward.Quantity == 1 && SupportsSelector(reward.Value),
        _ => CanGrant(reward),
    };

    internal void QueueMileageReward(Account account, long now, MailReward reward)
    {
        if (!SupportsShopReward(reward)) throw new InvalidDataException("Unsupported shop mail reward.");
        const int mileageSource = 18;
        Queue(account, mileageSource, now, int.MaxValue, reward);
    }

    internal void QueueAchievementReward(Account account, long now, MailReward reward)
    {
        if (!SupportsShopReward(reward)) throw new InvalidDataException("Unsupported achievement mail reward.");
        const int achievementSource = 11;
        Queue(account, achievementSource, now, int.MaxValue, reward);
    }

    internal void QueueGift(Account account, long now, MailReward reward)
    {
        if (!SupportsShopReward(reward)) throw new InvalidDataException("Unsupported gift mail reward.");
        Queue(account, 1, now, int.MaxValue, reward);
    }

    internal bool QueueAttendanceReward(Account account, long now, MailReward reward)
    {
        if (!SupportsShopReward(reward)) return false;
        const int attendanceSource = 10;
        const int observedLifetime = 7 * 86_400;
        Queue(account, attendanceSource, now, checked(now + observedLifetime), reward);
        return true;
    }

    internal bool SupportsSelector(int pool) =>
        SupportsItemSelector(pool) || craftingHeroes?.Supports(pool) == true;

    internal void QueueShopChoice(Account account, int pool, IReadOnlyList<ShopReward> candidates, long now)
    {
        var number = Queue(account, 104, now, int.MaxValue, new MailReward(307, pool, 1));
        var rows = Read(account, Messages);
        Find(rows.OfType<JsonObject>(), number)!["shopChoices"] = JsonSerializer.SerializeToNode(candidates
            .Select(x => new MailReward(x.Type, x.Value, x.Quantity, x.Highlight, x.Jackpot)));
        AccountProgressFragments.Save(account, Messages, rows);
    }

    internal static bool HasPendingPaidGoods(Account account, int goods, long now, WarPaidEntitlement entitlement) =>
        Open(Read(account, Messages), now).Any(row => row["paidContents"] is not null &&
            ((int?)row["mNo"] == goods && (entitlement.Kind != WarPaidKind.LegendChest ||
                    row["warEntitlement"]?.Deserialize<WarPaidEntitlement>()?.ChestReserved != true) ||
                entitlement.Ability > 0 &&
                row["warEntitlement"]?.Deserialize<WarPaidEntitlement>()?.Ability == entitlement.Ability));

    internal long QueuePaidGoods(Account account, int goodsId, ShopReward primary, IReadOnlyList<ShopReward> contents, long now,
        WarPaidEntitlement? entitlement = null, TermSubscriptionActivation? subscription = null)
    {
        var number = Queue(account, 30, now, int.MaxValue, new MailReward(primary.Type, primary.Value, primary.Quantity));
        var rows = Read(account, Messages);
        var row = Find(rows.OfType<JsonObject>(), number)!;
        row["mNo"] = goodsId;
        row["paidContents"] = JsonSerializer.SerializeToNode(contents);
        if (SnapshotNestedPackages(contents) is { } nestedContents) row[NestedContents] = nestedContents;
        if (entitlement is not null) row["warEntitlement"] = JsonSerializer.SerializeToNode(entitlement);
        if (subscription is not null) row[Subscription] = JsonSerializer.SerializeToNode(subscription);
        AccountProgressFragments.Save(account, Messages, rows);
        return number;
    }

    public bool SupportsItemSelector(int pool) => ItemSelector(pool) is not null;

    private MailReward[]? ItemSelector(int pool) =>
        content.Selectors.TryGetValue(pool, out var choices) && choices.Length > 0 &&
        choices.All(x => x.Type is 100 or 13 && CanGrant(x)) &&
        choices.Select(x => x.Value).Distinct().Count() == choices.Length ? choices : null;

    public IReadOnlyList<ShopReward>? SelectorCandidates(int pool) => SupportsSelector(pool) &&
        content.Selectors.TryGetValue(pool, out var choices) ? choices
            .Select(x => new ShopReward(x.Type, x.Value, x.Quantity, x.Highlight, x.Jackpot)).ToArray() : null;

    public bool SupportsShopCandidate(int pool, ShopReward reward) => reward.Type switch
    {
        13 => reward.Quantity > 0 && swords?.SupportsPick(reward.Value) == true,
        200 => reward.Quantity == 1 && craftingHeroes?.Supports(pool, reward.Value) == true,
        _ => false,
    };

    public bool SupportsPurchasedPackageReward(ShopReward reward, int? package = null) =>
        SupportsPurchasedPackageReward(reward, package, null, null);

    private bool SupportsPurchasedPackageReward(ShopReward reward, int? package, HashSet<int>? visiting,
        IReadOnlyDictionary<int, ShopReward[]>? snapshot) => reward.Type switch
    {
        103 => reward.Quantity > 0 && SupportsNestedPackage(reward.Value, visiting ?? new HashSet<int>(), snapshot),
        300 => reward.Quantity > 0 && SupportsRandomPool(reward.Value),
        307 => reward.Quantity > 0 && SupportsSelector(reward.Value),
        200 => reward.Quantity == 1 && package is { } source &&
            craftingHeroes?.SupportsPackage(source, reward.Value) == true,
        _ => CanGrant(new MailReward(reward.Type, reward.Value, reward.Quantity, reward.Highlight, reward.Jackpot)),
    };

    private bool SupportsNestedPackage(int package, HashSet<int> visiting, IReadOnlyDictionary<int, ShopReward[]>? snapshot)
    {
        if (!visiting.Add(package)) return false;
        var rows = snapshot is null ? inventory.PackageRewards(package) : snapshot.GetValueOrDefault(package);
        var supported = rows is { Count: > 0 } &&
            rows.All(row => SupportsPurchasedPackageReward(row, package, visiting, snapshot));
        visiting.Remove(package);
        return supported;
    }

    private JsonNode? SnapshotNestedPackages(IReadOnlyList<ShopReward> contents)
    {
        var children = new Dictionary<int, IReadOnlyList<ShopReward>>();
        CaptureChildren(contents);
        return children.Count == 0 ? null : JsonSerializer.SerializeToNode(children);

        void CaptureChildren(IReadOnlyList<ShopReward> rows)
        {
            foreach (var child in rows.Where(row => row.Type == 103))
            {
                var rewards = inventory.PackageRewards(child.Value) ??
                    throw new InvalidDataException("Missing nested product contents.");
                if (children.TryAdd(child.Value, rewards)) CaptureChildren(rewards);
            }
        }
    }

    public bool SupportsRandomPool(int pool) =>
        RandomRewards(pool) is { Length: > 0 } rewards && rewards.All(x => CanGrantRandom(pool, x.Reward));

    public void ValidateRandomPool(int pool)
    {
        if (!SupportsRandomPool(pool))
            throw new InvalidDataException($"Unsupported random mail pool {pool}.");
    }

    public long QueueRandom(Account account, int source, long sent, long expires, int pool)
    {
        ValidateRandomPool(pool);
        return Queue(account, source, sent, expires, new MailReward(300, pool, 1));
    }

    public int RecoverLegacyRandomBoxes(Account account, IReadOnlyDictionary<int, BoxRecoveryDelivery> sources, long now)
    {
        var rows = Read(account, Messages);
        var pending = new MailBatch(account, rows);
        var legacyMail = rows.OfType<JsonObject>().Where(row =>
            (int?)row["aType"] == 100 && (int?)row["aID"] is int pool &&
            sources.TryGetValue(pool, out var delivery) && !delivery.DeliverContents &&
            (int?)row["sType"] == 1 && (int?)row["aQty"] > 0 &&
            (int?)row["mNo"] == 0 && row["paidContents"] is null &&
            (long?)row["st"] is long sent && (long?)row["kt"] > sent)
            .Select(row => (Row: row, Copies: (int)row["aQty"]!)).ToArray();
        foreach (var (row, _) in legacyMail)
        {
            row["aType"] = 300;
            row["sType"] = sources[(int)row["aID"]!].MailSource;
            row["aQty"] = 1;
        }
        var count = legacyMail.Length;
        if (count > 0)
        {
            foreach (var (row, copies) in legacyMail)
            {
                // Recover the other copies using the original delivery period.
                var pool = (int)row["aID"]!;
                ValidateRandomPool(pool);
                for (var copy = 1; copy < copies; copy++)
                    pending.Add((int)row["sType"]!, (long)row["st"]!, (long)row["kt"]!, new(300, pool, 1));
                count = checked(count + copies - 1);
            }
        }
        var boxes = account.Items.Where(item => item.ItemType == 300 && sources.ContainsKey(item.ItemId) &&
            item.Quantity is > 0 and <= int.MaxValue && IsPlainBox(item)).ToArray();
        if (boxes.Length == 0)
        {
            if (count > 0) pending.Save();
            return count;
        }

        // Preserve the highest retired serial as well as unrelated state.
        var watermark = AccountProgressFragments.Read(account, "inventorySerial")?.AsObject() ?? new JsonObject();
        watermark["last"] = Math.Max((long?)watermark["last"] ?? 0, boxes.Max(box => box.InstanceId));
        AccountProgressFragments.Save(account, "inventorySerial", watermark);
        foreach (var box in boxes)
        {
            var delivery = sources[box.ItemId];
            if (delivery.DeliverContents)
            {
                var pack = new ShopReward(300, box.ItemId, (int)box.Quantity);
                foreach (var reward in inventory.Resolve(pack, 1, RandomNumberGenerator.GetInt32))
                {
                    var gift = new MailReward(reward.Type, reward.Value, reward.Quantity);
                    if (!CanGrant(gift)) throw new InvalidDataException("Unsupported legacy box reward.");
                    pending.Add(delivery.MailSource, now, int.MaxValue, gift);
                }
            }
            else
            {
                ValidateRandomPool(box.ItemId);
                for (var copy = 0; copy < box.Quantity; copy++)
                    pending.Add(delivery.MailSource, now, int.MaxValue, new(300, box.ItemId, 1));
            }
            count = checked(count + (int)box.Quantity);
            account.Items.Remove(box);
        }
        pending.Save();
        return count;
    }

    private static bool IsPlainBox(AccountItem item) => JsonNode.Parse(item.DetailsJson) is JsonObject value &&
        value.All(field => field.Key switch
        {
            "opt" => field.Value?.ToJsonString() == "\"\"",
            "enPt" or "lockYN" or "wear" or "enLv" => field.Value?.ToJsonString() == "0",
            _ => false,
        });

    // Scoped to one producer within the account transaction. Never retain rows across another mail mutation.
    private sealed class MailBatch(Account account, JsonArray rows)
    {
        private long? last;

        public long Add(int source, long sent, long expires, MailReward reward, int? heroPool = null,
            int? heroPackage = null, JsonNode? paidContents = null, JsonObject? equipment = null, JsonNode? nestedContents = null)
        {
            if (sent >= expires) throw new InvalidDataException("Mailbox producer supplied an invalid delivery period.");
            var number = checked((last ?? (long?)AccountProgressFragments.Read(account, Sequence) ?? FirstNumber - 1) + 1);
            var row = CreateRow(number, source, sent, expires, reward);
            if (heroPool is { } pool) row["heroPool"] = pool;
            if (heroPackage is { } package) row["heroPackage"] = package;
            if (paidContents is not null) row["paidContents"] = paidContents.DeepClone();
            if (equipment is not null) row[EquipmentSnapshot] = equipment.DeepClone();
            if (nestedContents is not null) row[NestedContents] = nestedContents.DeepClone();
            rows.Add(row);
            last = number;
            return number;
        }

        public void Save()
        {
            AccountProgressFragments.Save(account, Messages, rows);
            if (last is { } number) AccountProgressFragments.Save(account, Sequence, JsonValue.Create(number)!);
        }
    }

    private static long Queue(Account account, int source, long sent, long expires, MailReward reward,
        int? heroPool = null, JsonObject? equipment = null)
    {
        var batch = new MailBatch(account, Read(account, Messages));
        var number = batch.Add(source, sent, expires, reward, heroPool, equipment: equipment);
        batch.Save();
        return number;
    }

    internal static void QueueEmblemChoice(Account account, long number, int pool, int quantity, long now)
    {
        var pending = Read(account, EmblemChoices);
        // Established collection entitlements remain selectable until claimed.
        pending.Add(CreateRow(number, 11, now, int.MaxValue, new MailReward(307, pool, quantity)));
        AccountProgressFragments.Save(account, EmblemChoices, pending);
    }

    public Task<JsonObject?> ReceiveAsync(AccountSession session, string fingerprint, ReceiveMail request,
        Func<Account, MailClaim, long, JsonObject> project,
        Func<Account, int, long, LegendExtraClaim?> claimLegendExtras, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "AcquireMailItem", fingerprint, (account, now) =>
        {
            var pendingChoices = Read(account, EmblemChoices);
            if (Find(pendingChoices.OfType<JsonObject>(), request.Number) is { } choice)
            {
                if (request.ChoiceKind != 2 || !emblems.Pools.TryGetValue((int)choice["aID"]!, out var pool) ||
                    pool.Type != 307 || pool.Candidates.SingleOrDefault(x => x.ItemId == request.Choice) is not { } reward)
                    return null;
                return Claim(account, EmblemChoices, pendingChoices, [choice],
                    [new(100, reward.ItemId, reward.Qty, reward.Highlight, reward.Jackpot)], now);
            }
            var rows = Read(account, Messages);
            if (Find(Open(rows, now), request.Number) is not { } row)
                return null;
            var attachment = Attachment(row);
            if (row["paidContents"] is JsonArray contents)
            {
                if (request.Choice is not null) return null;
                var snapshot = contents.Deserialize<ShopReward[]>()!;
                var nested = row[NestedContents]?.Deserialize<Dictionary<int, ShopReward[]>>();
                var entitlement = row["warEntitlement"]?.Deserialize<WarPaidEntitlement>();
                var subscription = row[Subscription]?.Deserialize<TermSubscriptionActivation>();
                var package = attachment.Type == 103 ? attachment.Value : (int?)null;
                if (snapshot.Any(reward => !((reward.Type != 103 || nested is not null) &&
                        SupportsPurchasedPackageReward(reward, package, null, nested)) &&
                        !(entitlement is not null && reward.Type == 500) &&
                        !(subscription is not null && reward is { Type: 500, Quantity: 1 } && reward.Value == subscription.Group) &&
                        !(entitlement is not null && reward is { Type: 200, Quantity: 1 } &&
                          craftingHeroes?.Supports(attachment.Value, reward.Value) == true)))
                    return null;
                var rewards = snapshot.Select(x => new MailReward(x.Type, x.Value, x.Quantity, x.Highlight, x.Jackpot)).ToArray();
                JsonObject? activatedSubscription = null;
                if (subscription is not null)
                {
                    activatedSubscription = subscription.Apply(account, now);
                    rewards = rewards.Where(reward => reward.Type != 500).ToArray();
                }
                if (entitlement is not null)
                {
                    entitlement.Activate(account, now);
                    if (entitlement.Kind == WarPaidKind.LegendChest && rewards.All(CanGrant))
                        return Claim(account, Messages, rows, [row], rewards, now) is { } claimed
                            ? claimed with { Activated = entitlement.Kind } : null;
                    rewards = rewards.Where(reward => reward.Type != 500).ToArray();
                }
                // Older purchases of standalone goods may still be waiting in the product tab.
                if (attachment.Type != 103 && rewards.All(CanGrant))
                    return Claim(account, Messages, rows, [row], rewards, now);

                var expires = (long)row["kt"]!;
                var claim = Claim(account, Messages, rows, [row], [], now)!;
                var delivery = new MailBatch(account, rows);
                foreach (var reward in rewards)
                {
                    if (reward.Type == 103)
                    {
                        var childContents = JsonSerializer.SerializeToNode(nested![reward.Value]);
                        for (var copy = 0; copy < reward.Quantity; copy++)
                            delivery.Add(30, now, expires, new(103, reward.Value, 1), paidContents: childContents,
                                nestedContents: row[NestedContents]);
                    }
                    else if (reward.Type == 300)
                    {
                        ValidateRandomPool(reward.Value);
                        for (var copy = 0; copy < reward.Quantity; copy++)
                            delivery.Add(1, now, expires, new(300, reward.Value, 1));
                    }
                    else if (reward.Type == 307)
                    {
                        for (var copy = 0; copy < reward.Quantity; copy++)
                            delivery.Add(1, now, expires, reward with { Quantity = 1 });
                    }
                    else if (reward.Type == 200)
                    {
                        if (entitlement is not null && craftingHeroes?.Supports(attachment.Value, reward.Value) == true)
                            delivery.Add(1, now, expires, reward, attachment.Value);
                        else
                            delivery.Add(1, now, expires, reward, heroPackage: package);
                    }
                    else
                    {
                        if (!CanGrant(reward)) throw new InvalidDataException("Unsupported product reward.");
                        delivery.Add(1, now, expires, reward);
                    }
                }
                delivery.Save();
                var legendExtras = entitlement is { Kind: WarPaidKind.LegendExtra }
                    ? claimLegendExtras(account, entitlement.Group, now) : null;
                return claim with
                {
                    PendingCount = Count(account, now),
                    PackageId = attachment.Type == 103 ? attachment.Value : null,
                    PostedRewards = rewards.Concat(legendExtras?.Posted ?? []).ToArray(),
                    Activated = entitlement?.Kind,
                    ActivatedAbility = entitlement?.Ability,
                    LegendExtras = legendExtras,
                    Subscription = activatedSubscription,
                };
            }
            if (attachment.Type == 300 && request.Choice is null)
                return OpenRandom(account, rows, row, attachment, now);
            if (attachment.Type == 200 && request.Choice is null && (int?)row["heroPool"] is { } heroPool)
                return ClaimHero(account, rows, row, heroPool, attachment.Value, now);
            if (attachment.Type == 200 && request.Choice is null && (int?)row["heroPackage"] is { } heroPackage)
                return ClaimHero(account, rows, row, heroPackage, attachment.Value, now, fromPackage: true);
            if (attachment.Type == 307)
            {
                if (request is { ChoiceKind: 0, Choice: { } heroId } &&
                    craftingHeroes?.Supports(attachment.Value, heroId) == true)
                    return ClaimHero(account, rows, row, attachment.Value, heroId, now);
                var choices = row["shopChoices"]?.Deserialize<MailReward[]>() ?? ItemSelector(attachment.Value);
                if (choices is null || choices.SingleOrDefault(x => x.Value == request.Choice) is not { } chosen ||
                    !CanGrant(chosen) || chosen.Type != 13 && request.ChoiceKind is not (1 or 2))
                    return null;
                return Claim(account, Messages, rows, [row], [chosen], now);
            }
            return request.Choice is null && CanClaimAttachment(row, attachment)
                ? Claim(account, Messages, rows, [row], [attachment], now, attachments: true) : null;
        }, project, cancellationToken);

    public Task<JsonObject?> ReceiveAllAsync(AccountSession session, string fingerprint, ReceiveNormalMail request,
        Func<Account, MailClaim, long, JsonObject> project, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "AcquireMailItems", fingerprint, (account, now) =>
        {
            var rows = Read(account, Messages);
            var available = Open(rows, now).Select(row => (Row: row, Reward: Attachment(row)))
                .Where(x => x.Row["paidContents"] is null && CanClaimAttachment(x.Row, x.Reward) &&
                    (request.IncludeEnergy || x.Reward.Type != 2)).ToArray();
            return Claim(account, Messages, rows, available.Select(x => x.Row).ToArray(),
                available.Select(x => x.Reward).ToArray(), now, attachments: true);
        }, project, cancellationToken);

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint,
        Func<Account, long, MailClaim?> claim, Func<Account, MailClaim, long, JsonObject> project,
        CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            var key = "mailbox:" + operation + ":" + digest;
            if (await receipts.FindAsync(key, token) is { } saved)
            {
                var replay = JsonNode.Parse(saved.ValueJson)!.AsObject();
                if (replay.Remove(SubscriptionReceipt, out var activated) && (int?)activated is { } ability &&
                    replay["desc"] is JsonObject desc)
                {
                    var terms = TermSubscription.Read(account);
                    desc["termServiceList"] = terms;
                    if (TermSubscription.Latest(terms, ability) is { } current &&
                        desc["newTermService"]?[0] is JsonObject notice)
                    {
                        notice["newAbilityExpireTime"] = current["expireTime"]?.DeepClone();
                        notice["newAbilityRewardTime"] = current["rt"]?.DeepClone();
                    }
                }
                return replay;
            }
            // The old envelope is returned unchanged for an already receipted emblem selection.
            if (operation == "AcquireMailItem" &&
                await receipts.FindAsync("emblem:AcquireMailItem:" + digest, token) is { } legacy)
                return JsonNode.Parse(legacy.ValueJson)!.AsObject();
            if (claim(account, now) is not { } result) return null;
            var reply = project(account, result, now);
            var recorded = reply;
            if (result.Subscription?["abilityID"] is { } abilityId)
            {
                recorded = reply.DeepClone().AsObject();
                recorded[SubscriptionReceipt] = abilityId.DeepClone();
            }
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = recorded.ToJsonString() });
            return reply;
        }, cancellationToken);

    private MailClaim? Claim(Account account, string field, JsonArray rows, IReadOnlyList<JsonObject> selected,
        IReadOnlyList<MailReward> rewards, long now, bool attachments = false)
    {
        var granted = GrantAttachments(account, rewards, now,
            attachments ? selected.Select(row => row[EquipmentSnapshot] as JsonObject).ToArray() : null);
        if (granted is null) return null;
        foreach (var row in selected) rows.Remove(row);
        if (selected.Count != 0) AccountProgressFragments.Save(account, field, rows);
        return new(selected.Select(x => (long)x["no"]!).ToArray(), granted.Rewards, granted.Items, Count(account, now),
            SquadProgress: granted.SquadProgress, Emblems: granted.Emblems, Jarvis: granted.Jarvis,
            Costumes: granted.Costumes);
    }

    internal MailRewardGrant? GrantAttachments(Account account, IReadOnlyList<MailReward> rewards, long now,
        IReadOnlyList<JsonObject?>? equipment = null)
    {
        var changed = new Dictionary<long, AccountItem>();
        var ordinary = new List<MailReward>();
        JsonArray? costumes = null;
        var beforeSquads = rewards.Any(reward => reward.Type == 700) ? squads?.Project(account, now) : null;
        foreach (var (index, reward) in rewards.Index())
        {
            if (IsEmblem(reward) || IsChip(reward)) continue;
            if (reward.Type == 700)
            {
                if (!uniforms!.TryGrantCollectionReward(account, reward.Value, now, out var awarded)) return null;
                if (awarded)
                {
                    (costumes ??= []).Add(uniforms.CollectionRewardCostume(account, reward.Value, now)!);
                    ordinary.Add(reward);
                }
                continue;
            }
            var grants = equipment?[index] is JsonObject details
                ? inventory.GrantEquipment(account, reward.Value, reward.Quantity, details)
                : Grant(account, reward);
            foreach (var item in grants)
                changed[item.InstanceId] = item;
            if (reward.Type == 13)
                ordinary.Add(reward with { Type = 100, Value = grants[0].ItemId });
            else
                ordinary.Add(reward);
        }
        var badges = rewards.Where(IsEmblem).SelectMany(reward =>
            Enumerable.Repeat(new ShopReward(reward.Type, reward.Value, 1), reward.Quantity)).ToArray();
        var grantedEmblems = badges.Length > 0 ? emblemService.GrantShopRewards(account, badges, now) : null;
        foreach (var item in grantedEmblems?.Items ?? []) changed[item.InstanceId] = item;
        var chips = rewards.Index().Where(pair => IsChip(pair.Item))
            .Select(pair => (pair.Item, equipment?[pair.Index])).ToArray();
        var grantedChips = chips.Length > 0 ? jarvis!.GrantRewards(account, chips) : null;
        foreach (var item in grantedChips?.Items ?? []) changed[item.InstanceId] = item;
        return new(ordinary, changed.Values.ToArray(), costumes, squads?.Changes(account, now, beforeSquads),
            grantedEmblems, grantedChips);
    }

    internal MailReward? DrawReward(int pool, Func<int, int> draw)
    {
        var candidates = RandomRewards(pool);
        return candidates.Length != 0 && candidates.All(x => CanGrantRandom(pool, x.Reward))
            ? WeightedRewardChoice.Pick(candidates, x => x.Weight, draw).Reward : null;
    }

    internal CraftingHeroGrant? GrantContainerHero(Account account, int pool, int choice, long now, bool package) =>
        package ? craftingHeroes?.GrantPackage(account, pool, choice, now) : craftingHeroes?.Grant(account, pool, choice, now);

    private MailClaim? OpenRandom(Account account, JsonArray rows, JsonObject row, MailReward box, long now)
    {
        if (DrawReward(box.Value, RandomNumberGenerator.GetInt32) is not { } candidate) return null;
        if (candidate.Type == 200)
            return ClaimHero(account, rows, row, box.Value, candidate.Value, now);
        rows.Remove(row);
        AccountProgressFragments.Save(account, Messages, rows);
        var expires = (long)row["kt"]!;
        QueueNormal(account, 35, now, expires, candidate);
        return new([(long)row["no"]!], [box], [], Count(account, now), candidate);
    }

    private MailClaim? ClaimHero(Account account, JsonArray rows, JsonObject row, int pool, int choice, long now,
        bool fromPackage = false)
    {
        var hero = fromPackage ? craftingHeroes?.GrantPackage(account, pool, choice, now)
            : craftingHeroes?.Grant(account, pool, choice, now);
        if (hero is null) return null;
        var claim = Claim(account, Messages, rows, [row], [hero.Reward], now)!;
        return claim with { Hero = hero.Hero, Agent = hero.Agent, SquadProgress = hero.SquadProgress,
            Representative = hero.Representative };
    }

    private WeightedMailReward[] RandomRewards(int id)
    {
        if (craftingHeroes?.Draw(id) is { } heroDraw)
            return heroDraw.Select(x => new WeightedMailReward(x.Weight,
                new MailReward(x.Type, x.Value, x.Quantity, x.Highlight, x.Jackpot))).ToArray();
        if (emblems.Pools.TryGetValue(id, out var pool) && pool.Type == 300 && pool.Source == "official")
            return pool.Candidates.Select(x => new WeightedMailReward(x.Weight,
                new MailReward(100, x.ItemId, x.Qty, x.Highlight, x.Jackpot))).ToArray();
        return content.LocalRandom.GetValueOrDefault(id) ?? inventory.DrawCandidates(id).Select(x =>
            new WeightedMailReward(x.Weight, new MailReward(x.Type, x.Value, x.Quantity, x.Highlight, x.Jackpot))).ToArray();
    }

    private bool CanGrant(MailReward reward) => reward.Quantity > 0 &&
        (reward.Type == 6 || inventory.CanGrantFixed(reward.Type, reward.Value) ||
         reward.Type == 13 && swords?.SupportsPick(reward.Value) == true ||
         reward is { Type: 700, Quantity: 1 } && uniforms?.SupportsReward(reward.Value) == true ||
         IsEmblem(reward) || IsChip(reward));

    private bool CanGrantRandom(int pool, MailReward reward) =>
        CanGrant(reward) || reward is { Type: 200, Quantity: 1 } && craftingHeroes?.Supports(pool, reward.Value) == true;

    private bool CanClaimAttachment(JsonObject row, MailReward reward) =>
        row[EquipmentSnapshot] is JsonObject
            ? reward.Type == 100 && reward.Quantity > 0 &&
              (inventory.SupportsEquipmentSnapshot(reward.Value) || IsChip(reward))
            : CanGrant(reward);

    private bool IsEmblem(MailReward reward) => reward.Type == 100 && emblemService.IsEmblem(reward.Value);
    private bool IsChip(MailReward reward) => reward.Type == 100 && jarvis?.IsChip(reward.Value) == true;

    private IReadOnlyList<AccountItem> Grant(Account account, MailReward reward)
    {
        switch (reward.Type)
        {
            case 13: return swords!.GrantPick(account, reward.Value, reward.Quantity);
            case 6:
                var profile = AccountProgressFragments.Read(account, "accountInfo")!.AsObject();
                profile["chaoticStone"] = checked((long)profile["chaoticStone"]! + reward.Quantity);
                AccountProgressFragments.Save(account, "accountInfo", profile);
                break;
            case 200: break; // The hero selector already applied the roster mutation.
            default: return inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity);
        }
        return [];
    }

    private static JsonArray Read(Account account, string field) =>
        AccountProgressFragments.Read(account, field)?.AsArray() ?? new();

    private static IEnumerable<JsonObject> Open(JsonArray rows, long now) =>
        rows.OfType<JsonObject>().Where(x => (long)x["st"]! <= now && now < (long)x["kt"]!);

    private static JsonObject? Find(IEnumerable<JsonObject> rows, long number) =>
        rows.SingleOrDefault(x => (long)x["no"]! == number);

    private static MailReward Attachment(JsonObject row) => new((int)row["aType"]!, (int)row["aID"]!, (int)row["aQty"]!);

    private static JsonObject CreateRow(long number, int source, long sent, long expires, MailReward reward) =>
        new() { ["no"] = number, ["sType"] = source, ["st"] = sent, ["sNo"] = 0, ["aType"] = reward.Type,
            ["aQty"] = reward.Quantity, ["aID"] = reward.Value, ["kt"] = expires, ["nm"] = "", ["mNo"] = 0 };
}
