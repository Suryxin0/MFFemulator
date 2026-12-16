using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record EquipmentResult(string Operation, long Now, JsonObject Equipment,
    IReadOnlyList<InventoryAmount> Items, JsonObject Ugi, JsonObject Aro,
    int TryCount = 1, int? AddEp = null, int? BaseEp = null, int? SuccessType = null,
    EquipmentOptionResult? Option = null);
public sealed record EquipmentOptionResult(int Flag, int Group, int Slot, int PreviousType,
    int CurrentType, long Price, long TotalPrice, IReadOnlyList<int> Attempts);

// Ordinary equipment only. Account storage owns atomicity and replay. The old
// implementation's arbitrary counts, fixed catalog sizes and invalid errors
// are not imported. Tables are from the target client version.
public sealed class EquipmentService(IHeroGrowthAccountStore accounts, EquipmentContent content,
    Func<int, int, int>? random = null)
{
    private readonly Func<int, int, int> draw = random ?? RandomNumberGenerator.GetInt32;

    public Task<EquipmentResult?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> p, CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<EquipmentResult>(session, async (account, receipts, now, token) =>
        {
            if (!p.TryGetValue("heroGroupID", out var groupText) || !int.TryParse(groupText, out var group)
                || !p.TryGetValue("equipType", out var slotText) || !int.TryParse(slotText, out var slot)) return null;
            var key = "equipment:" + operation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(p.Where(x => x.Key != "uID").OrderBy(x => x.Key)))));
            if (await receipts.FindAsync(key, token) is { } previous)
                return JsonSerializer.Deserialize<EquipmentResult>(previous.ValueJson, JsonSerializerOptions.Web);
            var hero = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == group);
            if (hero is null) return null;
            var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            var equipment = details["equipments"]!.AsArray().Select(x => x!.AsObject())
                .SingleOrDefault(x => (int?)x["type"] == slot);
            if (equipment is null || !content.Equipment.TryGetValue((int)equipment["id"]!, out var definition)
                || definition.Group != group || definition.Slot != slot) return null;
            EquipmentResult? result;
            if (operation == "ChangeEquipmentOption") result = ChangeOption(account, equipment, definition, p, now);
            else
            {
                if (p.GetValueOrDefault("useCash") != "0") return null; // No observed cash wire contract in this module.
                result = operation == "AutoEnchantEquipment"
                    ? AutoUpgrade(account, hero, equipment, now)
                    : operation == "EnchantEquipment" ? ManualUpgrade(account, equipment, p, now) : null;
            }
            if (result is null) return null;
            hero.DetailsJson = details.ToJsonString();
            receipts.Add(new HeroGrowthReceipt { RequestKey = key,
                ValueJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
            return result;
        }, cancellationToken);

    private EquipmentResult? ManualUpgrade(Account account, JsonObject equipment,
        IReadOnlyDictionary<string, string> p, long now)
    {
        if (!content.Transitions.TryGetValue((int)equipment["id"]!, out var edge)
            || !p.TryGetValue("isn", out var encoded)) return null;
        var serialsText = Encoding.ASCII.GetString(Convert.FromBase64String(encoded));
        var serials = serialsText.Length == 0 ? [] : serialsText.Split(',').Select(long.Parse).ToArray();
        var selected = SelectMaterials(account, edge, serials);
        if (selected is null) return null;
        return Step(account, equipment, edge, selected, "equipment", now);
    }

    private EquipmentResult? AutoUpgrade(Account account, AccountCharacter hero, JsonObject equipment, long now)
    {
        var initialId = (int)equipment["id"]!;
        if (!content.Transitions.TryGetValue(initialId, out var initial)) return null;
        var changed = new Dictionary<long, InventoryAmount>();
        var seen = new HashSet<int>();
        EquipmentResult? result = null;
        var attempts = 0;
        while (content.Transitions.TryGetValue((int)equipment["id"]!, out var edge))
        {
            var currentId = (int)equipment["id"]!;
            var target = content.Equipment[edge.Target];
            // Auto-enhance reaches the affordable deterministic ladder, or one
            // adjacent random rank. It never starts a new random rank silently.
            if (initial.Mode != "random" && edge.Mode == "random") break;
            if (hero.Level < target.Level || Coin(account).Amount < edge.Coin)
            {
                if (initial.Mode == "random") return null;
                break;
            }
            var selected = SelectMaterials(account, edge, null);
            if (selected is null)
            {
                if (initial.Mode == "random") return null;
                break;
            }
            if (edge.Mode != "random" && !seen.Add(currentId))
                throw new InvalidDataException("Cyclic equipment content.");
            result = Step(account, equipment, edge, selected, "equipmentAuto", now);
            foreach (var item in result.Items) changed[item.InstanceId] = item;
            attempts++;
            if (initial.Mode == "random" && (int)equipment["id"]! != initialId) break;
        }
        return result is null ? null : result with { Items = changed.Values.ToArray(), TryCount = attempts,
            AddEp = null, BaseEp = null, SuccessType = null };
    }

    private List<(AccountItem Item, long Quantity)>? SelectMaterials(Account account,
        EquipmentTransition edge, long[]? serials)
    {
        var selected = new List<(AccountItem, long)>();
        if (serials is not null && serials.Distinct().Count() != serials.Length) return null;
        foreach (var material in edge.Materials)
        {
            var remaining = material.Quantity;
            var matching = account.Items.Where(x => x.ItemId == material.Id && x.ItemType == material.Type).ToArray();
            IEnumerable<AccountItem> candidates;
            candidates = serials is null ? matching.OrderBy(x => x.InstanceId)
                : serials.Select(isn => matching.SingleOrDefault(x => x.InstanceId == isn)).OfType<AccountItem>().ToArray();
            foreach (var item in candidates)
            {
                var quantity = Math.Min(remaining, item.Quantity);
                if (quantity <= 0) continue;
                selected.Add((item, quantity));
                remaining -= quantity;
                if (remaining == 0) break;
            }
            if (remaining != 0) return null;
        }
        if (serials is not null && serials.Any(isn => !selected.Any(x => x.Item1.InstanceId == isn))) return null;
        return selected;
    }

    private EquipmentResult Step(Account account, JsonObject equipment, EquipmentTransition edge,
        List<(AccountItem Item, long Quantity)> selected, string operation, long now)
    {
        int? added = null, basis = null, success = null;
        var ep = (int?)equipment["ep"] ?? 0;
        var upgraded = edge.Mode != "random";
        if (edge.Mode == "random")
        {
            var point = content.Points[edge.PointKey!];
            var index = Weighted(point.Outcomes.Select(x => x.Weight).ToArray());
            success = index + 1;
            basis = point.Outcomes[0].Points;
            added = point.Outcomes[index].Points;
            ep = checked(ep + added.Value);
            upgraded = ep >= point.Maximum;
        }
        var changes = selected.Select(x => InventoryChanges.Consume(account, x.Item, x.Quantity)).ToArray();
        Coin(account).Amount -= edge.Coin;
        if (upgraded)
        {
            equipment["id"] = edge.Target;
            var target = content.Equipment[edge.Target];
            if (target.OptionGroup != 0)
            {
                var text = (string?)equipment["opt"] ?? "";
                var inherited = text.Length == 0 ? (int?)null : int.Parse(text.Split(',')[0].Split('-')[1]);
                var options = content.Options[target.OptionGroup];
                var option = inherited is { } type ? options.Single(x => x.Type == type)
                    : options[Weighted(options.Select(x => x.Weight).ToArray())];
                var value = draw(option.Minimum, option.Maximum + 1);
                var next = $"{target.OptionGroup}-{option.Type}-{value}";
                equipment["opt"] = text.Length == 0 ? next : text + "," + next;
            }
            ep = 0;
        }
        equipment["ep"] = ep;
        return Result(account, equipment, operation, now, changes) with
            { AddEp = added, BaseEp = basis, SuccessType = success };
    }

    private EquipmentResult? ChangeOption(Account account, JsonObject equipment, EquipmentDefinition definition,
        IReadOnlyDictionary<string, string> p, long now)
    {
        if (definition.OptionGroup == 0 || !p.TryGetValue("flag", out var flagText) || !int.TryParse(flagText, out var flag)
            || !p.TryGetValue("targetOptionType", out var targetText) || !int.TryParse(targetText, out var target)) return null;
        var rows = content.Options[definition.OptionGroup];
        var previous = (string?)equipment["opt"] ?? "";
        var options = previous.Length == 0 ? [] : previous.Split(',');
        var previousType = options.Length == 0 ? 0 : int.Parse(options[0].Split('-')[1]);
        var attempts = new List<int>();
        var selected = 0;
        var value = 0;
        // The observed flag=1 response is one batch of at most ten attempts;
        // the client can request further batches. Not a stored gameplay cap.
        var count = flag == 1 ? content.OptionBatchCount : 1;
        for (var i = 0; i < count && Coin(account).Amount >= definition.OptionChangePrice; i++)
        {
            var row = rows[Weighted(rows.Select(x => x.Weight).ToArray())];
            selected = row.Type;
            value = draw(row.Minimum, row.Maximum + 1);
            attempts.Add(selected);
            Coin(account).Amount -= definition.OptionChangePrice;
            if (target != 0 && target == selected) break;
        }
        if (attempts.Count == 0) return null;
        equipment["opt"] = options.Length == 0 ? $"{definition.OptionGroup}-{selected}-{value}"
            : string.Join(',', options.Select(x => { var fields = x.Split('-'); return $"{fields[0]}-{selected}-{fields[2]}"; }));
        return Result(account, equipment, "equipmentOption", now, []) with
        { TryCount = attempts.Count, Option = new EquipmentOptionResult(flag, definition.Group, definition.Slot,
            previousType, selected, definition.OptionChangePrice, checked(definition.OptionChangePrice * attempts.Count), attempts) };
    }

    private int Weighted(IReadOnlyList<int> weights)
    {
        var roll = draw(0, weights.Sum());
        for (var i = 0; i < weights.Count; i++) if ((roll -= weights[i]) < 0) return i;
        throw new InvalidDataException("Incomplete equipment distribution.");
    }

    private static AccountBalance Coin(Account account) => account.Balances.Single(x => x.Resource == "gcoin");
    private static EquipmentResult Result(Account account, JsonObject equipment, string operation, long now,
        IReadOnlyList<InventoryAmount> items)
    {
        var ugi = JsonNode.Parse(account.Progress.Single(x => x.Name == "ugi").ValueJson)!.AsObject();
        foreach (var balance in account.Balances) ugi[balance.Resource] = balance.Amount;
        var aro = account.Progress.SingleOrDefault(x => x.Name == "aro");
        return new EquipmentResult(operation, now, equipment.DeepClone().AsObject(), items, ugi,
            aro is null ? new JsonObject() : JsonNode.Parse(aro.ValueJson)!.AsObject());
    }
}
