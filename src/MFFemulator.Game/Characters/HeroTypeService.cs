using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Characters;

public sealed record HeroTypeContent(string SourceVersion, string BundleSha256,
    IReadOnlyDictionary<string, int> UnlockConditions, IReadOnlyDictionary<long, int> Heroes,
    IReadOnlyDictionary<string, HeroTypeRule> Rules, IReadOnlyDictionary<int, int> Tickets,
    int MaterialRecipeRevision, IReadOnlyList<HeroTypeMaterialRecipe> MaterialRecipes)
{
    public static HeroTypeContent Load(string path)
    {
        var content = JsonSerializer.Deserialize<HeroTypeContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (content?.MaterialRecipeRevision != 1 || content.MaterialRecipes is not { Count: > 0 })
            throw new InvalidDataException("Hero type material recipes are missing or use an unsupported revision.");
        return content;
    }
}
public sealed record HeroTypeRule(long Coin, int Probability, int MaterialId, int MaterialType, long Quantity);
public sealed record HeroTypeResult(string Operation, long Now, int Group, int Level,
    bool Success, InventoryAmount Item, JsonObject Ugi, JsonObject Aro);

public sealed partial class HeroTypeService(IHeroGrowthAccountStore accounts, HeroTypeContent content,
    Func<int, int, int>? random = null, ItemIndexContent? itemIndex = null, HigherGrowthContent? higher = null)
{
    private readonly Func<int, int, int> draw = random ?? RandomNumberGenerator.GetInt32;
    private readonly IReadOnlyDictionary<int, ItemDefinition> additionalTickets = itemIndex?.Items
        .Where(x => x.ItemType is 320 or 336 or 337).ToDictionary(x => x.ItemId)
        ?? new Dictionary<int, ItemDefinition>();

    public static bool HandlesTicket(string? itemType) => itemType is "320" or "321" or "336" or "337";
    public Task<HeroTypeResult?> HandleAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> p, CancellationToken cancellationToken = default) =>
        accounts.ExecuteGrowthAsync<HeroTypeResult>(session, async (account, receipts, now, token) =>
        {
            if (!p.TryGetValue("heroGroupID", out var groupText) || !int.TryParse(groupText, out var group)
                || !p.TryGetValue("isn", out var encoded)) return null;
            var key = "heroType:" + operation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(p.Where(x => x.Key != "uID").OrderBy(x => x.Key)))));
            if (await receipts.FindAsync(key, token) is { } old)
                return JsonSerializer.Deserialize<HeroTypeResult>(old.ValueJson, JsonSerializerOptions.Web);
            var hero = account.Characters.SingleOrDefault(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == group);
            if (hero is null || !content.Heroes.TryGetValue(hero.CharacterId, out var typeGroup)) return null;
            var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
            // Current client SetMaterialAndLock reads these GAME_CONFIG fields
            // and IsPotentialOpen (pg > 0). No invented quest/claim predicate.
            if (hero.Level < content.UnlockConditions["ATTR_ENCHANT_UNLOCK_LEVEL"]
                || ((int?)details["pg"] ?? 0) < content.UnlockConditions["ATTR_ENCHANT_UNLOCK_POTENTIAL"]) return null;
            var ticketType = p.GetValueOrDefault("itemType");
            var ticket = operation == "UseItem" && HandlesTicket(ticketType);
            if (!ticket && operation != "EnchantHeroAttribute") return null;
            var serial = long.Parse(ticket ? encoded : Encoding.ASCII.GetString(Convert.FromBase64String(encoded)));
            var item = account.Items.SingleOrDefault(x => x.InstanceId == serial);
            if (item is null) return null;
            var level = (int?)details["attrLv"] ?? 0;
            bool success;
            InventoryAmount changed;
            if (ticket)
            {
                if (item.Quantity < 1 || item.ItemType != int.Parse(ticketType!)) return null;
                int target;
                if (item.ItemType == 321)
                {
                    if (!content.Tickets.TryGetValue(item.ItemId, out target)) return null;
                }
                else
                {
                    if (!additionalTickets.TryGetValue(item.ItemId, out var definition) || definition.ItemType != item.ItemType)
                        return null;
                    target = definition.UseValue;
                    if (item.ItemType is 320 or 336 && target != level + 1) return null;
                    if (item.ItemType == 320 && (higher is null || !higher.Heroes.TryGetValue(hero.CharacterId, out var form)
                        || HeroGrowTypes.StartTier(form.GrowType) != 1)) return null;
                    if (!content.Rules.ContainsKey($"{typeGroup}:{target}")) return null;
                }
                if (target <= level) return null;
                changed = InventoryChanges.Consume(account, item, 1);
                level = target; success = true;
            }
            else
            {
                if (!content.Rules.TryGetValue($"{typeGroup}:{level + 1}", out var rule)
                    || item.ItemId != rule.MaterialId || item.ItemType != rule.MaterialType
                    || item.Quantity < rule.Quantity) return null;
                changed = InventoryChanges.Consume(account, item, rule.Quantity);
                CurrencyChanges.Spend(account, "gcoin", rule.Coin);
                success = draw(0, 1000000) < rule.Probability;
                if (success) level++;
            }
            details["attrLv"] = level;
            hero.DetailsJson = details.ToJsonString();
            var ugi = CurrencyChanges.Project(account);
            var aro = account.Progress.SingleOrDefault(x => x.Name == "aro");
            var result = new HeroTypeResult(ticket ? "heroAttributeTicket" : "heroAttribute", now, group, level,
                success, changed, ugi, aro is null ? new JsonObject() : JsonNode.Parse(aro.ValueJson)!.AsObject());
            receipts.Add(new HeroGrowthReceipt { RequestKey = key,
                ValueJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
            return result;
        }, cancellationToken);
}
