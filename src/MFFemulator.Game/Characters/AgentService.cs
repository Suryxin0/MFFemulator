using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public abstract record AgentAction;
public sealed record AgentPoint(int Ability, int Level);
public sealed record SelectAgentPoints(IReadOnlyList<AgentPoint> Points) : AgentAction;
public sealed record ResetAgentPoints : AgentAction;
public sealed record EnchantAgent(long Token, IReadOnlyDictionary<long, int> Materials) : AgentAction;
public sealed record AgentResult(JsonObject Progress, IReadOnlyList<AccountItem> ChangedItems);

public sealed class AgentService(IHeroGrowthAccountStore accounts, HeroGrowthContent growth, AgentContent content,
    ItemIndexContent itemIndex)
{
    private readonly Dictionary<int, ItemDefinition> items = itemIndex.Items.ToDictionary(x => x.ItemId);
    private readonly Dictionary<(int Type, int Grade), AgentMaterial> rules =
        content.EnchantMaterials.ToDictionary(x => (x.ItemType, x.ItemGrade));

    public Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint, AgentAction action,
        Func<Account, AgentResult, long, JsonObject> project, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, ct) =>
        {
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            var key = $"agent:{operation}:{digest}";
            if (await receipts.FindAsync(key, ct) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var progress = HeroAgentGrowth.Snapshot(account, growth);
            IReadOnlyList<AccountItem> changed = [];
            switch (action)
            {
                case SelectAgentPoints select:
                    SetPoints(progress, select.Points);
                    break;
                case ResetAgentPoints:
                    CurrencyChanges.Spend(account, "gcoin", content.ResetGold);
                    SetPoints(progress, []);
                    break;
                case EnchantAgent enchant:
                    if (Enchant(account, progress, enchant) is not { } updates) return null;
                    changed = updates;
                    break;
            }
            AccountProgressFragments.Save(account, "aro", progress);
            var response = project(account, new AgentResult(progress, changed), now);
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    private static void SetPoints(JsonObject progress, IReadOnlyList<AgentPoint> points)
    {
        progress["agal"] = new JsonArray(points.Select(x => (JsonNode?)new JsonObject
            { ["agsId"] = x.Ability, ["agsLv"] = x.Level }).ToArray());
        progress["agsp"] = Math.Max(0, (long)progress["aglv"]! - 1 - points.Sum(x => (long)x.Level));
    }

    private IReadOnlyList<AccountItem>? Enchant(Account account, JsonObject progress, EnchantAgent request)
    {
        var owned = account.Items.ToDictionary(x => x.InstanceId);
        if (request.Materials.Count == 0 || !owned.TryGetValue(request.Token, out var token) ||
            token.ItemId != content.TokenItemId) return null;
        var changes = new List<(AccountItem Item, int Quantity)>();
        long exp = 0;
        long cost = 0;
        foreach (var (serial, quantity) in request.Materials)
        {
            if (!owned.TryGetValue(serial, out var item) || quantity > item.Quantity ||
                (int?)JsonNode.Parse(item.DetailsJson)?["wear"] == 1 ||
                !items.TryGetValue(item.ItemId, out var definition) ||
                !rules.TryGetValue((item.ItemType, definition.Grade), out var rule)) return null;
            exp = checked(exp + (long)rule.Exp * quantity);
            cost = checked(cost + (long)rule.Cost * quantity);
            changes.Add((item, quantity));
        }
        if (token.Quantity < cost) return null;
        var previousLevel = (int)progress["agel"]!;
        var totalExp = checked((long)progress["agee"]! + exp);
        var level = content.EnchantLevel(totalExp);
        progress["agee"] = totalExp;
        progress["agel"] = level;
        progress["aglv"] = (int)progress["aggl"]! + level;
        progress["agsp"] = checked((long)progress["agsp"]! + level - previousLevel);
        foreach (var (item, quantity) in changes) InventoryChanges.Consume(account, item, quantity);
        if (cost > 0) InventoryChanges.Consume(account, token, cost);
        return changes.Select(x => x.Item).Append(token).ToArray();
    }
}
