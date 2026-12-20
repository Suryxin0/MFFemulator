using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Server.Protocol;

internal sealed class CraftingRequests(CraftingContent content, CraftingService crafting)
{
    public JsonObject Info(Account account, long now) => Info(account, crafting.Read(account, now), now);

    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token) => Parse(operation, fields) is { } action
        ? crafting.ExecuteAsync(session, operation, MutationFingerprint.For(fields), action, Project, token)
        : Task.FromResult<JsonObject?>(null);

    public static CraftingAction? Parse(string operation, IReadOnlyDictionary<string, string> fields)
    {
        bool Number(string field, out int value) =>
            int.TryParse(fields.GetValueOrDefault(field), NumberStyles.None, CultureInfo.InvariantCulture, out value);

        if (operation == "UpgradeShieldMachine" && Number("machineID", out var machine) &&
            Decode(fields.GetValueOrDefault("isn")) is { } materials)
        {
            var serials = new List<long>();
            foreach (var row in materials)
            {
                if (!Serial(row, out var serial)) return null;
                serials.Add(serial);
            }
            return new UpgradeCraftingMachine(machine, serials.Distinct().ToArray());
        }

        if (operation != "ExchangeItem" || !Number("exchangeID", out var recipe) ||
            !Number("exchangeCnt", out var count) || !Number("materialGroupID", out var group) ||
            !Number("isUsingCash", out var cash) || cash is not (0 or 1) ||
            Decode(fields.GetValueOrDefault("data")) is not { } selections) return null;
        var submitted = new List<CraftingSelection>();
        foreach (var row in selections)
        {
            var parts = row.Split('-');
            if (parts.Length != 3 || !Serial(parts[0], out var serial) ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var slot) ||
                !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var quantity)) return null;
            submitted.Add(new(serial, slot, quantity));
        }
        return new CraftItem(recipe, count, group, cash == 1, submitted);
    }

    public JsonObject Info(Account account, CraftingMachine machine, long now)
    {
        var desc = Machine(machine);
        desc["exchangeProb"] = Odds();
        desc["ugi"] = CurrencyChanges.Project(account);
        desc["probVersion"] = content.ProbabilityRevision;
        return Envelope(now, desc);
    }

    public JsonObject Project(Account account, CraftingResult result, long now)
    {
        var updates = new JsonArray(result.Items.Select(x => (JsonNode?)InventoryChanges.ProjectItem(x)).ToArray());
        var desc = Machine(result.Machine);
        if (result.History is { } history)
        {
            desc = new JsonObject
            {
                ["exchangeInfo"] = desc,
                ["exchangeCnt"] = history.Count,
                ["history"] = new JsonArray(history.Select(x => (JsonNode?)new JsonObject
                {
                    ["resultType"] = x.Result, ["type"] = x.Type, ["value"] = x.Value, ["qty"] = x.Quantity,
                }).ToArray()),
                ["updateItemList"] = updates,
                ["isSendMail"] = result.SentSelector ? 1 : 0,
                ["unreadMailCount"] = MailboxService.Count(account, now),
            };
        }
        else desc["item"] = updates;
        desc["ugi"] = CurrencyChanges.Project(account);
        desc["probVersion"] = content.ProbabilityRevision;
        return Envelope(now, desc);
    }

    private JsonObject Machine(CraftingMachine machine) => new()
    {
        ["machineLV"] = machine.Level,
        ["machineID"] = content.MachineId,
        ["exchangeLimit"] = new JsonArray(machine.Counts.Select(x => (JsonNode?)new JsonObject
            { ["gID"] = x.Recipe, ["count"] = x.Count, ["limitTime"] = x.ResetAt }).ToArray()),
    };

    private JsonArray Odds() => new(content.Recipes.Values.OrderBy(x => x.ExchangeId).Select(x => (JsonNode?)new JsonObject
        { ["exchangeID"] = x.ExchangeId, ["jackpotProb"] = x.JackpotProb, ["succProb"] = x.SuccProb }).ToArray());

    private static JsonObject Envelope(long now, JsonObject desc) => new() { ["err"] = 0, ["now"] = now, ["desc"] = desc };

    private static string[]? Decode(string? value)
    {
        if (string.IsNullOrEmpty(value)) return [];
        try
        {
            return Encoding.ASCII.GetString(Convert.FromBase64String(value.Replace(' ', '+'))).Split(',');
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static bool Serial(string value, out long serial) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out serial) && serial > 0;
}
