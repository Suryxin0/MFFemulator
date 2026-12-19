using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record MailReward(int Type, int Value, int Quantity, int Highlight = 0, int Jackpot = 0);
public sealed record ReceiveMail(long Number, int? Choice, int ChoiceKind);
public sealed record ReceiveNormalMail(bool IncludeEnergy);
public sealed record MailClaim(IReadOnlyList<long> Numbers, IReadOnlyList<MailReward> Rewards,
    IReadOnlyList<AccountItem> UpdatedItems, int PendingCount, MailReward? SentReward = null,
    JsonObject? Hero = null, JsonObject? Agent = null, JsonArray? SquadProgress = null, long? Representative = null);

public sealed class MailboxService(IHeroGrowthAccountStore accounts, EmblemContent emblems,
    MailboxContent content, RewardInventory inventory, CraftingHeroRewards? craftingHeroes = null)
{
    private const string Messages = "mailboxMessages";
    private const string EmblemChoices = "emblemCollectionChoices";
    private const string Sequence = "mailboxSequence";
    private const long FirstNumber = 7_000_000_000_000_000_000;

    public static JsonArray List(Account account, long now) =>
        new(Open(Read(account, Messages), now).Concat(Read(account, EmblemChoices).OfType<JsonObject>())
            .Select(x => x.DeepClone()).ToArray());

    public static int Count(Account account, long now) =>
        Open(Read(account, Messages), now).Count() + Read(account, EmblemChoices).Count;

    public long QueueNormal(Account account, int source, long sent, long expires, MailReward reward)
    {
        if (!CanGrant(reward))
            throw new InvalidDataException("Mailbox producer supplied an unsupported reward.");
        return Queue(account, source, sent, expires, reward);
    }

    public long QueueItemSelector(Account account, int source, long sent, long expires, int pool)
    {
        if (!SupportsItemSelector(pool))
            throw new InvalidDataException("Mailbox producer supplied an unsupported item selector.");
        return Queue(account, source, sent, expires, new MailReward(307, pool, 1));
    }

    internal long QueueCraftingSelector(Account account, int pool, long now)
    {
        if (!SupportsCraftingSelector(pool))
            throw new InvalidDataException("Crafting supplied an unsupported selector.");
        return Queue(account, 1, now, int.MaxValue, new MailReward(307, pool, 1));
    }

    internal bool SupportsCraftingSelector(int pool) =>
        SupportsItemSelector(pool) || craftingHeroes?.Supports(pool) == true;

    internal bool SupportsItemSelector(int pool) =>
        content.Selectors.TryGetValue(pool, out var choices) &&
        choices.All(x => x.Type == 100 && CanGrant(x)) && choices.Select(x => x.Value).Distinct().Count() == choices.Length;

    public long QueueRandom(Account account, int source, long sent, long expires, int pool)
    {
        var rewards = RandomRewards(pool);
        if (rewards.Length == 0 || rewards.Any(x => !CanGrant(x.Reward)))
            throw new InvalidDataException("Mailbox producer supplied an unsupported random pool.");
        return Queue(account, source, sent, expires, new MailReward(300, pool, 1));
    }

    private static long Queue(Account account, int source, long sent, long expires, MailReward reward)
    {
        if (sent >= expires) throw new InvalidDataException("Mailbox producer supplied an invalid delivery period.");
        var number = checked(((long?)AccountProgressFragments.Read(account, Sequence) ?? FirstNumber - 1) + 1);
        var rows = Read(account, Messages);
        rows.Add(CreateRow(number, source, sent, expires, reward));
        AccountProgressFragments.Save(account, Messages, rows);
        AccountProgressFragments.Save(account, Sequence, JsonValue.Create(number)!);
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
        Func<Account, MailClaim, long, JsonObject> project, CancellationToken cancellationToken) =>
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
            if (attachment.Type == 300 && request.Choice is null)
                return OpenRandom(account, rows, row, attachment, now);
            if (attachment.Type == 307)
            {
                if (request is { ChoiceKind: 0, Choice: { } heroId } &&
                    craftingHeroes?.Grant(account, attachment.Value, heroId, now) is { } hero)
                {
                    var claim = Claim(account, Messages, rows, [row], [hero.Reward], now);
                    return claim with { Hero = hero.Hero, Agent = hero.Agent, SquadProgress = hero.SquadProgress,
                        Representative = hero.Representative };
                }
                if (request.ChoiceKind is not (1 or 2) || !content.Selectors.TryGetValue(attachment.Value, out var choices) ||
                    choices.SingleOrDefault(x => x.Value == request.Choice) is not { } chosen || !CanGrant(chosen))
                    return null;
                return Claim(account, Messages, rows, [row], [chosen], now);
            }
            return request.Choice is null && CanGrant(attachment) ? Claim(account, Messages, rows, [row], [attachment], now) : null;
        }, project, cancellationToken);

    public Task<JsonObject?> ReceiveAllAsync(AccountSession session, string fingerprint, ReceiveNormalMail request,
        Func<Account, MailClaim, long, JsonObject> project, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "AcquireMailItems", fingerprint, (account, now) =>
        {
            var rows = Read(account, Messages);
            var available = Open(rows, now).Select(row => (Row: row, Reward: Attachment(row)))
                .Where(x => CanGrant(x.Reward) && (request.IncludeEnergy || x.Reward.Type != 2)).ToArray();
            return Claim(account, Messages, rows, available.Select(x => x.Row).ToArray(),
                available.Select(x => x.Reward).ToArray(), now);
        }, project, cancellationToken);

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint,
        Func<Account, long, MailClaim?> claim, Func<Account, MailClaim, long, JsonObject> project,
        CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            var key = "mailbox:" + operation + ":" + digest;
            if (await receipts.FindAsync(key, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            // The old envelope is returned unchanged for an already receipted emblem selection.
            if (operation == "AcquireMailItem" &&
                await receipts.FindAsync("emblem:AcquireMailItem:" + digest, token) is { } legacy)
                return JsonNode.Parse(legacy.ValueJson)!.AsObject();
            if (claim(account, now) is not { } result) return null;
            var reply = project(account, result, now);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = reply.ToJsonString() });
            return reply;
        }, cancellationToken);

    private MailClaim Claim(Account account, string field, JsonArray rows, IReadOnlyList<JsonObject> selected,
        IReadOnlyList<MailReward> rewards, long now)
    {
        var changed = new Dictionary<long, AccountItem>();
        foreach (var reward in rewards)
            foreach (var item in Grant(account, reward))
                changed[item.InstanceId] = item;
        foreach (var row in selected) rows.Remove(row);
        if (selected.Count != 0) AccountProgressFragments.Save(account, field, rows);
        return new(selected.Select(x => (long)x["no"]!).ToArray(), rewards, changed.Values.ToArray(), Count(account, now));
    }

    private MailClaim? OpenRandom(Account account, JsonArray rows, JsonObject row, MailReward box, long now)
    {
        var roll = RandomNumberGenerator.GetInt32(1_000_000);
        foreach (var candidate in RandomRewards(box.Value))
        {
            roll -= candidate.Weight;
            if (roll >= 0) continue;
            rows.Remove(row);
            AccountProgressFragments.Save(account, Messages, rows);
            QueueNormal(account, 35, now, (long)row["kt"]!, candidate.Reward);
            return new([(long)row["no"]!], [box], [], Count(account, now), candidate.Reward);
        }
        return null;
    }

    private WeightedMailReward[] RandomRewards(int id)
    {
        if (emblems.Pools.TryGetValue(id, out var pool) && pool.Type == 300 && pool.Source == "official")
            return pool.Candidates.Select(x => new WeightedMailReward(x.Weight,
                new MailReward(100, x.ItemId, x.Qty, x.Highlight, x.Jackpot))).ToArray();
        return content.LocalRandom.GetValueOrDefault(id) ?? [];
    }

    private bool CanGrant(MailReward reward) => reward.Quantity > 0 &&
        (reward.Type is 2 or 3 or 4 or 6 || reward.Type == 100 && inventory.CanAdd(reward.Value));

    private IReadOnlyList<AccountItem> Grant(Account account, MailReward reward)
    {
        switch (reward.Type)
        {
            case 2: CurrencyChanges.Add(account, "ge", reward.Quantity); break;
            case 3: CurrencyChanges.Add(account, "gcoin", reward.Quantity); break;
            case 4: CurrencyChanges.Add(account, "gcashFree", reward.Quantity); break;
            case 6:
                var profile = AccountProgressFragments.Read(account, "accountInfo")!.AsObject();
                profile["chaoticStone"] = checked((long)profile["chaoticStone"]! + reward.Quantity);
                AccountProgressFragments.Save(account, "accountInfo", profile);
                break;
            case 100: return inventory.Add(account, reward.Value, reward.Quantity);
            case 200: break; // The hero selector already applied the roster mutation.
            default: throw new InvalidDataException("Stored normal mail has an unsupported attachment.");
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
