using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Inventory;

public sealed record OpenItemPackage(long Serial, int ItemType, int Quantity, int? Choice = null);
public sealed record ItemPackageResult(AccountItem Consumed, IReadOnlyList<AccountItem> Changed,
    IReadOnlyList<ShopReward> Rewards, JsonArray? Heroes = null, JsonObject? Agent = null,
    long? Representative = null, JsonArray? SquadProgress = null, JsonArray? Costumes = null,
    ShopEmblemGrants? Emblems = null, JarvisGrants? Jarvis = null, int? PendingMailCount = null);

public sealed class ItemPackageService(IAccountReceiptStore accounts, RewardInventory inventory, Func<int, int>? random = null,
    MailboxService? mailbox = null, SquadService? squads = null)
{
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;

    public bool CanOpen(int itemId) =>
        inventory.ContainerRewards(itemId) is not null ||
        mailbox is not null && inventory.InventoryContainer(itemId) is { } definition && (definition.ItemType switch
        {
            307 => mailbox.SelectorCandidates(definition.UseValue) is { Count: > 0 },
            300 => mailbox.SupportsRandomPool(definition.UseValue),
            _ => ProductContents(definition.UseValue) is not null,
        });

    public Task<JsonObject?> OpenAsync(AccountSession session, string fingerprint, OpenItemPackage request,
        Func<Account, ItemPackageResult, long, JsonObject> project, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "item-package:UseItem:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (await receipts.FindAsync(key, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            var box = account.Items.SingleOrDefault(x => x.InstanceId == request.Serial && x.ItemType == request.ItemType);
            if (box is null || request.Quantity <= 0 || box.Quantity < request.Quantity) return null;

            var result = inventory.ContainerRewards(box.ItemId) is { } contents
                ? OpenOrdinary(account, box, contents, request.Quantity)
                : OpenSpecialized(account, box, request, now);
            if (result is null) return null;
            var reply = project(account, result, now);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = reply.ToJsonString() });
            return reply;
        }, cancellationToken);

    private ItemPackageResult OpenOrdinary(Account account, AccountItem box, IReadOnlyList<ShopReward> contents, int quantity)
    {
        var rewards = contents.SelectMany(x => inventory.Resolve(x, quantity, draw)).ToArray();
        InventoryChanges.Consume(account, box, quantity);
        var changed = new Dictionary<long, AccountItem> { [box.InstanceId] = box };
        foreach (var reward in rewards)
            foreach (var item in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
                changed[item.InstanceId] = item;
        return new(box, changed.Values.ToArray(), rewards);
    }

    private ItemPackageResult? OpenSpecialized(Account account, AccountItem box, OpenItemPackage request, long now)
    {
        if (mailbox is null || inventory.InventoryContainer(box.ItemId) is not { } definition) return null;
        var pool = definition.UseValue;
        IReadOnlyList<ShopReward>? contents;
        if (definition.ItemType == 307)
        {
            if (mailbox.SelectorCandidates(pool)?.SingleOrDefault(row => row.Value == request.Choice) is not { } chosen)
                return null;
            contents = [chosen];
        }
        else if (definition.ItemType == 300)
        {
            if (!mailbox.SupportsRandomPool(pool)) return null;
            contents = [new ShopReward(300, pool, 1)];
        }
        else
        {
            contents = ProductContents(pool);
            if (contents is null) return null;
        }

        var beforeSquads = squads?.Project(account, now);
        var heroes = new Dictionary<int, JsonObject>();
        var rewards = new List<MailReward>();
        JsonObject? agent = null;
        long? representative = null;
        int? pendingMail = null;
        bool AddReward(MailReward reward, int source, bool package)
        {
            if (reward.Type == 200)
            {
                if (mailbox.GrantContainerHero(account, source, reward.Value, now, package) is not { } grant) return false;
                if (grant.Hero is { } hero) heroes[(int)hero["gid"]!] = hero;
                agent = grant.Agent ?? agent;
                representative = grant.Representative ?? representative;
                rewards.Add(grant.Reward);
            }
            else rewards.Add(reward);
            return true;
        }

        InventoryChanges.Consume(account, box, request.Quantity);
        foreach (var entry in contents)
        {
            var quantity = checked(entry.Quantity * request.Quantity);
            switch (entry.Type)
            {
                case 103:
                    mailbox.QueueCopies(account, now, new(103, entry.Value, 1), quantity, inventory.PackageRewards(entry.Value));
                    pendingMail = MailboxService.Count(account, now);
                    break;
                case 300:
                    for (var copy = 0; copy < quantity; copy++)
                        if (mailbox.DrawReward(entry.Value, draw) is not { } drawn || !AddReward(drawn, entry.Value, false))
                            return null;
                    break;
                case 307:
                    mailbox.QueueCopies(account, now, new(307, entry.Value, 1), quantity);
                    pendingMail = MailboxService.Count(account, now);
                    break;
                case 200:
                    for (var copy = 0; copy < quantity; copy++)
                        if (!AddReward(new(200, entry.Value, 1, entry.Highlight, entry.Jackpot), pool,
                            ItemPackageContent.IsContainer(definition.ItemType))) return null;
                    break;
                default:
                    rewards.Add(new(entry.Type, entry.Value, quantity, entry.Highlight, entry.Jackpot));
                    break;
            }
        }
        if (mailbox.GrantAttachments(account, rewards, now) is not { } result) return null;
        return new(box, result.Items.Prepend(box).DistinctBy(row => row.InstanceId).ToArray(),
            result.Rewards.Select(row => new ShopReward(row.Type, row.Value, row.Quantity, row.Highlight, row.Jackpot)).ToArray(),
            heroes.Count == 0 ? null : new JsonArray(heroes.Values.Cast<JsonNode>().ToArray()), agent, representative,
            squads?.Changes(account, now, beforeSquads), result.Costumes, result.Emblems, result.Jarvis, pendingMail);
    }

    private IReadOnlyList<ShopReward>? ProductContents(int package) =>
        mailbox is not null && inventory.PackageRewards(package) is { Count: > 0 } contents &&
        contents.All(row => mailbox.SupportsPurchasedPackageReward(row, package)) ? contents : null;
}
