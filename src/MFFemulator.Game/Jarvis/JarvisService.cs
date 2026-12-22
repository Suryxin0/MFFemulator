using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public abstract record JarvisAction;
public sealed record LockJarvisData(int MaterialId, bool Locked) : JarvisAction;
public sealed record SaveJarvisPreset(int Number, int[] Slots) : JarvisAction;
public sealed record GrowJarvisItem(int ItemId, long[] Materials, bool Reroll) : JarvisAction;
public sealed record BreakJarvisData(IReadOnlyDictionary<int, int> Amounts) : JarvisAction;
public sealed record JarvisConversion(int Original, int Item, int Quantity);
public sealed record JarvisGrants(IReadOnlyList<JsonObject> Chips, IReadOnlyList<JarvisConversion> Converted,
    IReadOnlyList<AccountItem> Items);

public sealed class JarvisService(IHeroGrowthAccountStore accounts, JarvisContent data, ItemIndexContent inventory,
    Func<int, int>? random = null)
{
    public const string StateField = "userTeamBuffInfo";
    private const string ChipList = "teamBuffItemList";
    private const string DataList = "teamBuffDataList";
    private const string PresetList = "teamBuffPresetList";
    private readonly Dictionary<int, JarvisChip> dataChips = data.Chips.Values.ToDictionary(x => x.MaterialId);
    private readonly Dictionary<int, ItemDefinition> definitions = inventory.Items.ToDictionary(x => x.ItemId);
    private readonly Dictionary<(int, int), JarvisBreak> breakRules = data.Breaks.ToDictionary(x => (x.Grade, x.IsPremium));
    private readonly Func<int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private readonly int slots = data.Chips.Values.Max(x => x.Slot);

    public static JsonNode? SavedState(Account account) => AccountProgressFragments.Read(account, StateField);

    internal bool IsChip(int id) => data.Chips.ContainsKey(id);

    internal JarvisGrants GrantRewards(Account account, IEnumerable<(MailReward Reward, JsonObject? Details)> rewards)
    {
        var state = ReadState(account);
        var chips = state[ChipList]!.AsArray();
        var attached = new List<JsonObject>();
        var converted = new List<JarvisConversion>();
        var changed = new Dictionary<long, AccountItem>();
        foreach (var (reward, details) in rewards)
        {
            var id = reward.Value;
            for (var index = 0; index < reward.Quantity; index++)
            {
                if (Find(chips, "id", id) is null)
                {
                    var chip = new JsonObject
                    {
                        ["id"] = id, ["upgradeLevel"] = (int?)details?["enLv"] ?? 0,
                        ["optionData"] = (string?)details?["opt"] ?? data.RollOptions(id, 0, draw),
                    };
                    chips.Add(chip);
                    attached.Add(chip.DeepClone().AsObject());
                    continue;
                }

                var definition = definitions[id];
                var replacement = breakRules[(definition.Grade, definition.ItemType == 16 ? 1 : 0)];
                var item = definitions[replacement.ItemId];
                foreach (var row in InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack, replacement.ItemQty))
                    changed[row.InstanceId] = row;
                converted.Add(new(id, item.ItemId, replacement.ItemQty));
            }
        }
        if (attached.Count > 0) AccountProgressFragments.Save(account, StateField, state);
        return new(attached, converted, changed.Values.ToArray());
    }

    public Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint, JarvisAction action,
        CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = "jarvis:" + operation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var state = ReadState(account);
            var desc = action switch
            {
                LockJarvisData x => Lock(state, x),
                SaveJarvisPreset x => SavePreset(state, x),
                GrowJarvisItem x => Grow(account, state, x),
                BreakJarvisData x => Break(account, state, x),
                _ => null,
            };
            if (desc is null) return null;
            if (action is GrowJarvisItem growth)
                AchievementEvent.Record(account, growth.Reroll ? AchievementActivity.ChangeChipOptions : AchievementActivity.UpgradeChip);
            AccountProgressFragments.Save(account, StateField, state);
            desc[StateField] = state;
            desc["ugi"] = CurrencyChanges.Project(account);
            var reply = new JsonObject { ["err"] = 0, ["now"] = now, ["desc"] = desc };
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = reply.ToJsonString() });
            return reply;
        }, cancellationToken);

    private static JsonObject ReadState(Account account)
    {
        var state = SavedState(account)?.AsObject() ?? new JsonObject();
        foreach (var field in new[] { ChipList, DataList, PresetList })
            if (!state.ContainsKey(field)) state[field] = new JsonArray();
        return state;
    }

    private JsonObject? Lock(JsonObject state, LockJarvisData action)
    {
        if (!dataChips.ContainsKey(action.MaterialId)) return null;
        var materials = state[DataList]!.AsArray();
        var row = Find(materials, "dataID", action.MaterialId);
        if (row is null)
        {
            row = new JsonObject { ["dataID"] = action.MaterialId, ["itemQty"] = 0 };
            materials.Add(row);
        }
        row["lockYN"] = action.Locked ? 1 : 0;
        return new JsonObject();
    }

    private JsonObject? SavePreset(JsonObject state, SaveJarvisPreset action)
    {
        if (action.Slots.Length != slots) return null;
        var chips = state[ChipList]!.AsArray();
        for (var i = 0; i < action.Slots.Length; i++)
        {
            var id = action.Slots[i];
            if (id != 0 && (!data.Chips.TryGetValue(id, out var chip) || chip.Slot != i + 1 ||
                Find(chips, "id", id) is null)) return null;
        }
        var presets = state[PresetList]!.AsArray();
        var row = Find(presets, "presetNo", action.Number);
        if (row is null)
        {
            row = new JsonObject { ["presetNo"] = action.Number };
            presets.Add(row);
        }
        row["slots"] = new JsonArray(action.Slots.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        return new JsonObject();
    }

    private JsonObject? Grow(Account account, JsonObject state, GrowJarvisItem action)
    {
        if (!data.Chips.ContainsKey(action.ItemId) || Find(state[ChipList]!.AsArray(), "id", action.ItemId) is not { } chip ||
            (int?)chip["upgradeLevel"] is not { } level) return null;
        JarvisMaterials requirements;
        if (action.Reroll) requirements = data.Reroll[action.ItemId];
        else
        {
            var upgrade = data.Upgrades[action.ItemId].SingleOrDefault(x => x.Upgrade == level + 1);
            if (upgrade is null) return null;
            requirements = new(upgrade.TeamBuffItemId, upgrade.MaterialIds, upgrade.MaterialQtys, upgrade.Gold);
        }
        var stacks = new List<(AccountItem Item, int Quantity)>();
        var dataRows = new List<(JsonObject Row, int Quantity)>();
        for (var i = 0; i < requirements.MaterialIds.Length; i++)
        {
            var id = requirements.MaterialIds[i];
            var quantity = requirements.MaterialQtys[i];
            if (quantity == 0) continue;
            if (dataChips.ContainsKey(id))
            {
                var row = Find(state[DataList]!.AsArray(), "dataID", id);
                if (row is null || (int?)row["itemQty"] is not { } owned || owned < quantity) return null;
                dataRows.Add((row, quantity));
            }
            else
            {
                var stack = account.Items.SingleOrDefault(x => x.ItemId == id && x.Quantity >= quantity &&
                    action.Materials.Contains(x.InstanceId));
                if (stack is null) return null;
                stacks.Add((stack, quantity));
            }
        }
        var optionData = action.Reroll ? data.RollOptions(action.ItemId, level, draw) :
            data.UpgradeOptions(action.ItemId, level + 1, (string?)chip["optionData"] ?? "");
        foreach (var (row, quantity) in dataRows) row["itemQty"] = (int)row["itemQty"]! - quantity;
        foreach (var (item, quantity) in stacks) InventoryChanges.Consume(account, item, quantity);
        chip["optionData"] = optionData;
        if (!action.Reroll) chip["upgradeLevel"] = level + 1;
        CurrencyChanges.Spend(account, "gcoin", requirements.Gold);
        return new JsonObject { ["updateItemList"] = new JsonArray(stacks.Select(x => (JsonNode?)InventoryChanges.ProjectItem(x.Item)).ToArray()) };
    }

    private JsonObject? Break(Account account, JsonObject state, BreakJarvisData action)
    {
        if (action.Amounts.Count == 0) return null;
        var rewards = new Dictionary<int, int>();
        foreach (var (id, quantity) in action.Amounts)
        {
            if (quantity <= 0 || !dataChips.ContainsKey(id) || Find(state[DataList]!.AsArray(), "dataID", id) is not { } material ||
                (int?)material["itemQty"] is not { } owned || owned < quantity) return null;
            var definition = definitions[id];
            var reward = breakRules[(definition.Grade, definition.ItemType == 141 ? 1 : 0)];
            rewards[reward.ItemId] = checked(rewards.GetValueOrDefault(reward.ItemId) + reward.ItemQty * quantity);
            material["itemQty"] = owned - quantity;
        }
        var rows = new JsonArray();
        var attached = new JsonArray();
        foreach (var (id, quantity) in rewards)
        {
            var item = definitions[id];
            foreach (var x in InventoryChanges.Add(account, id, item.ItemType, item.MaxStack, quantity))
                rows.Add(InventoryChanges.ProjectItem(x));
            attached.Add(new JsonObject { ["type"] = 100, ["id"] = 0, ["value"] = id,
                ["qty"] = quantity, ["hl"] = 0, ["orderID"] = 0 });
        }
        return new JsonObject { ["updateItemList"] = rows, ["attachedItemList"] = attached, ["isSendMail"] = 0 };
    }

    private static JsonObject? Find(JsonArray rows, string key, int id) =>
        rows.OfType<JsonObject>().SingleOrDefault(x => (int?)x[key] == id);
}
