using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public abstract record EmblemAction;
public sealed record MakeEmblem(int Id) : EmblemAction;
public sealed record GrowEmblem(int Id, int TargetLevel, long MapSerial, long CommonSerial) : EmblemAction;
public sealed record ClaimEmblemCollection(int Collection, int GradeTotal) : EmblemAction;
public sealed record ClaimEmblemSupport : EmblemAction;
public sealed partial class EmblemService(IHeroGrowthAccountStore accounts, EmblemContent data, ItemIndexContent inventory,
    RewardInventory awards)
{
    public const string StateField = "userEmblemInfo";
    private const string Emblems = "emblemList";
    private const string Claims = "collectionRewardList";
    private const string Slots = "supportSlot";
    private const int CommonMaterial = 9821;
    private const long Day = 86_400;
    // Login's nextMidnight marks the 15:00 UTC daily reset in the target sample.
    private const long ResetTimeUtc = 15 * 3600;
    private readonly Dictionary<int, ItemDefinition> definitions = inventory.Items.ToDictionary(x => x.ItemId);
    private readonly Dictionary<int, EmblemSupport[]> bySlot = data.Support.Values.ToDictionary(x => x[0].SlotId);

    public static bool HasSavedState(Account account) => account.Progress.Any(x => x.Name == StateField);

    public static long NextReset(long now)
    {
        var fromReset = now - ResetTimeUtc;
        return (fromReset / Day + 1) * Day + ResetTimeUtc;
    }

    public JsonObject Project(Account account, long now)
    {
        var state = Read(account);
        foreach (var slot in state[Slots]!.AsArray().OfType<JsonObject>())
            RefreshPreview(account, slot, now);
        return state;
    }

    public Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint, EmblemAction action,
        CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "emblem:" + operation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var state = Read(account);
            var desc = action switch
            {
                MakeEmblem x => Make(account, state, x),
                GrowEmblem x => Grow(account, state, x),
                ClaimEmblemCollection x => ClaimCollection(account, state, x, now),
                ClaimEmblemSupport => ClaimSupport(account, state, now),
                _ => null,
            };
            if (desc is null) return null;
            AccountProgressFragments.Save(account, StateField, state);
            desc["ugi"] = CurrencyChanges.Project(account);
            desc["probVersion"] = data.ProbabilityRevision;
            var reply = new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = reply.ToJsonString() });
            return reply;
        }, cancellationToken);

    public JsonObject ReadResponse(Account account, long now) => new()
    {
        ["err"] = 0,
        ["now"] = now,
        ["desc"] = new JsonObject { [StateField] = Project(account, now), ["ugi"] = CurrencyChanges.Project(account),
            ["probVersion"] = data.ProbabilityRevision },
    };

    private static JsonObject Read(Account account)
    {
        var state = AccountProgressFragments.Read(account, StateField)?.AsObject() ?? new JsonObject();
        foreach (var field in new[] { Emblems, Claims, Slots })
            if (!state.ContainsKey(field)) state[field] = new JsonArray();
        return state;
    }

    private JsonObject? Make(Account account, JsonObject state, MakeEmblem action)
    {
        if (!data.Emblems.TryGetValue(action.Id, out var definition)) return null;
        var owned = state[Emblems]!.AsArray();
        var emblem = owned.OfType<JsonObject>().SingleOrDefault(x => (int?)x["emblemID"] == action.Id);
        var updates = new JsonArray();
        if (emblem is null)
        {
            var material = definitions[definition.MapId];
            var stacks = account.Items.Where(x => x.ItemId == material.ItemId && x.ItemType == material.ItemType && x.Quantity > 0)
                .OrderBy(x => x.InstanceId).ToArray();
            if (stacks.Sum(x => x.Quantity) < definition.EmblemToMapQty) return null;

            long remaining = definition.EmblemToMapQty;
            foreach (var stack in stacks)
            {
                if (remaining == 0) break;
                var used = Math.Min(stack.Quantity, remaining);
                InventoryChanges.Consume(account, stack, used);
                updates.Add(InventoryChanges.ProjectItem(stack));
                remaining -= used;
            }
            emblem = new JsonObject { ["emblemID"] = action.Id, ["level"] = 1 };
            owned.Add(emblem);
        }
        return new() { [StateField] = state.DeepClone(), ["emblemInfo"] = emblem.DeepClone(), ["updateItemList"] = updates };
    }

    private JsonObject? Grow(Account account, JsonObject state, GrowEmblem action)
    {
        if (!data.Emblems.TryGetValue(action.Id, out var definition) ||
            !data.Levels.ContainsKey(action.TargetLevel) ||
            state[Emblems]!.AsArray().OfType<JsonObject>().SingleOrDefault(x => (int?)x["emblemID"] == action.Id) is not { } emblem ||
            (int?)emblem["level"] is not { } current || current < 1 || current >= action.TargetLevel) return null;
        var rules = Enumerable.Range(current + 1, action.TargetLevel - current).Select(level => data.Levels[level]).ToArray();
        var mapQuantity = rules.Sum(x => x.MaterialQty1);
        var commonQuantity = rules.Sum(x => x.MaterialQty2);
        var map = Material(account, action.MapSerial, definition.MapId, mapQuantity);
        var common = Material(account, action.CommonSerial, CommonMaterial, commonQuantity);
        if (mapQuantity > 0 && map is null || commonQuantity > 0 && common is null) return null;
        var updates = new JsonArray();
        if (map is not null)
        {
            InventoryChanges.Consume(account, map, mapQuantity);
            updates.Add(InventoryChanges.ProjectItem(map));
        }
        if (common is not null)
        {
            InventoryChanges.Consume(account, common, commonQuantity);
            updates.Add(InventoryChanges.ProjectItem(common));
        }
        CurrencyChanges.Spend(account, "gcoin", rules.Sum(x => (long)x.CostGold));
        emblem["level"] = action.TargetLevel;
        return new() { ["emblemInfo"] = emblem.DeepClone(), ["updateItemList"] = updates };
    }

    private static AccountItem? Material(Account account, long serial, int id, int quantity) => quantity == 0
        ? null : account.Items.SingleOrDefault(x => x.InstanceId == serial && x.ItemId == id && x.Quantity >= quantity);

    private JsonObject? ClaimCollection(Account account, JsonObject state, ClaimEmblemCollection action, long now)
    {
        if (!data.Rewards.TryGetValue(action.Collection, out var rewards) ||
            rewards.SingleOrDefault(x => x.GradeTotal == action.GradeTotal) is not { } reward ||
            reward.RewardType is not (100 or 300 or 307 or 801)) return null;
        var members = data.Collections[action.Collection].ToHashSet();
        var progress = state[Emblems]!.AsArray().OfType<JsonObject>().Where(x => members.Contains((int?)x["emblemID"] ?? 0))
            .Sum(x => data.Levels[(int)x["level"]!].Grade);
        if (progress < action.GradeTotal) return null;

        var key = action.Collection.ToString(CultureInfo.InvariantCulture);
        var claims = state[Claims]!.AsArray();
        var existing = claims.OfType<JsonObject>().SingleOrDefault(x => x.ContainsKey(key));
        var steps = ((string?)existing?[key] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToHashSet();
        var reply = RewardReply(state);
        if (!steps.Add(action.GradeTotal)) return reply;
        if (reward.RewardType == 100) AddReward(account, reply, reward.RewardValue, reward.RewardQty);
        else if (reward.RewardType == 300) AddRandomReward(account, reply, data.Pools[reward.RewardValue]);
        else if (reward.RewardType == 307) QueueChoice(account, reply, reward, now);
        else
        {
            var pool = bySlot[reward.RewardValue];
            var slots = state[Slots]!.AsArray();
            var rule = pool[0];
            var slot = slots.OfType<JsonObject>().SingleOrDefault(x => (int?)x["slotGroup"] == rule.SlotGroupId);
            if (slot is null || (int?)slot["level"] < rule.Level)
            {
                var isNew = slot is null;
                if (isNew)
                {
                    slot = new JsonObject { ["slotGroup"] = rule.SlotGroupId, ["lastRewardTime"] = 0 };
                    slots.Add(slot);
                }
                slot!["slotID"] = rule.SlotId;
                slot["level"] = rule.Level;
                SetReward(slot, Draw(account, pool, now));
                reply["slotRewardInfo"] = new JsonArray(new JsonObject
                    { ["slotID"] = rule.SlotId, ["newSlot"] = isNew ? 1 : 0, ["slotReplace"] = isNew ? 0 : 1 });
            }
        }
        if (existing is null)
        {
            existing = new JsonObject();
            claims.Add(existing);
        }
        existing[key] = string.Join(',', steps.OrderDescending());
        reply["emblemInfo"] = state.DeepClone();
        return reply;
    }

    private JsonObject ClaimSupport(Account account, JsonObject state, long now)
    {
        var reply = RewardReply(state);
        var claimable = state[Slots]!.AsArray().OfType<JsonObject>()
            .Where(x => ((long?)x["lastRewardTime"] ?? 0) < NextReset(now) - Day).ToArray();
        var totals = new Dictionary<int, int>();
        foreach (var slot in claimable)
        {
            RefreshPreview(account, slot, now);
            var id = (int)slot["rewardValue"]!;
            totals[id] = checked(totals.GetValueOrDefault(id) + (int)slot["rewardQty"]!);
            slot["lastRewardTime"] = now;
        }
        foreach (var (id, qty) in totals) AddReward(account, reply, id, qty);
        reply["emblemInfo"] = state.DeepClone();
        return reply;
    }

    private void RefreshPreview(Account account, JsonObject slot, long now)
    {
        if ((int?)slot["slotID"] is not { } slotId || !bySlot.TryGetValue(slotId, out var pool)) return;
        if ((long?)slot["lastRewardTime"] >= NextReset(now) - Day) return;
        SetReward(slot, Draw(account, pool, now));
    }

    private EmblemSupport Draw(Account account, EmblemSupport[] pool, long now)
    {
        // A stable draw per account, slot and reset day keeps the preview and
        // claim consistent across reads and reconnects without storing a read.
        var seed = FormattableString.Invariant($"{account.Id}:{account.Generation}:{pool[0].SlotId}:{NextReset(now)}");
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        var roll = (int)(BinaryPrimitives.ReadUInt64LittleEndian(bytes) % 10_000);
        foreach (var reward in pool)
        {
            roll -= reward.Prob;
            if (roll < 0) return reward;
        }
        throw new InvalidDataException("Emblem support draw is outside its verified pool.");
    }

    private static void SetReward(JsonObject slot, EmblemSupport reward)
    {
        slot["rewardType"] = reward.RewardType;
        slot["rewardValue"] = reward.RewardValue;
        slot["rewardQty"] = reward.RewardQty;
    }

    private static JsonObject RewardReply(JsonObject state) => new()
    {
        ["emblemInfo"] = state.DeepClone(), ["isSendMail"] = 0,
        ["updateItemList"] = new JsonArray(), ["attachedItemList"] = new JsonArray(),
    };

    private void AddReward(Account account, JsonObject reply, int id, int qty)
    {
        var item = definitions[id];
        var updates = reply["updateItemList"]!.AsArray();
        foreach (var stack in InventoryChanges.Add(account, id, item.ItemType, item.MaxStack, qty))
            updates.Add(InventoryChanges.ProjectItem(stack));
        reply["attachedItemList"]!.AsArray().Add(new JsonObject
            { ["hl"] = 0, ["orderID"] = 0, ["qty"] = qty, ["id"] = 0, ["type"] = 100, ["value"] = id });
    }
}
