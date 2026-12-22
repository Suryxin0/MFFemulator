using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Story;

public sealed record StoryCombine(WarMissionRewards Award, IReadOnlyList<InventoryAmount> Materials);

public sealed class StoryPiecesService(IHeroGrowthAccountStore accounts, WarContent content,
    HigherGrowthContent higher, RewardInventory inventory)
{
    internal WarReward? DrawClear(Account account, StoryStage stage, int survivors, IReadOnlyList<long> team,
        Func<int, int, int> draw)
    {
        var rules = content.StoryPieceRules[stage.StageId].ToArray();
        if (rules.Length == 0) return null;
        var groups = team.ToHashSet();
        var eligible = content.StorySynergy[stage.ThemeId].ToDictionary(row => row.Group);
        var bonusHeroes = account.Characters.Count(row =>
            higher.Heroes.TryGetValue(row.CharacterId, out var form) && groups.Contains(form.Group) &&
            eligible.TryGetValue(form.Group, out var need) && form.Tier >= need.Tier && form.Grade >= need.Grade &&
            row.Level >= need.Level);
        var survivorRule = Math.Clamp(survivors, rules.Min(row => row.Survived), rules.Max(row => row.Survived));
        var rule = rules.FirstOrDefault(row => row.Survived == survivorRule &&
            row.Bonus == Math.Min(bonusHeroes, survivorRule));
        if (rule is null) return null;
        var pool = content.Candidates[rule.Pool].Where(row => inventory.CanGrantFixed(row.Type, row.Value)).ToArray();
        if (pool.Length == 0) return null;
        var difficulty = stage.IsUltimate ? 2 : 1;
        var pieces = content.StoryPieceRecipes[(stage.ThemeId, difficulty)]
            .Select(row => row.Item).ToHashSet();
        var piece = pool.FirstOrDefault(row => pieces.Contains(row.Value));
        var materials = pool.Where(row => !pieces.Contains(row.Value)).ToArray();
        if (piece is not null && (materials.Length == 0 || draw(0, 100) < content.StoryPieceChance(rule.Bonus))) return piece;
        if (materials.Length == 0) return null;
        return content.StoryPieceMaterialWeights.TryGetValue((stage.ThemeId, difficulty, rule.Pool), out var weights)
            ? WeightedRewardChoice.Pick(materials, row => weights[row], count => draw(0, count))
            : materials[draw(0, materials.Length)];
    }

    internal IReadOnlyList<AccountItem> Grant(Account account, WarReward reward) =>
        inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity);

    public Task<JsonObject?> CombineAsync(AccountSession session, int theme, int difficulty,
        IReadOnlyList<long> serials, int count, string? fingerprint, Func<Account, StoryCombine, long, JsonObject> respond,
        CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : "story:combine:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var recipe = content.StoryPieceRecipes[(theme, difficulty)].OrderBy(row => row.Position).ToArray();
            var box = difficulty == 2 ? 4020001 : 4010001;
            var pool = new ShopReward(300, box, count);
            if (recipe.Length == 0 || count < 1 || count > content.StoryCombineMaximum || !inventory.CanResolve(pool))
                return null;
            var candidates = account.Items.Where(item => recipe.Any(row => row.Item == item.ItemId) &&
                (serials.Count == 0 || serials.Contains(item.InstanceId))).ToLookup(item => item.ItemId);
            if (recipe.Any(row => candidates[row.Item].Sum(item => item.Quantity) < (long)row.Quantity * count))
                return null;
            var materials = new List<InventoryAmount>();
            foreach (var row in recipe)
            {
                var remaining = (long)row.Quantity * count;
                foreach (var item in candidates[row.Item].OrderBy(item => item.InstanceId))
                {
                    var quantity = Math.Min(remaining, item.Quantity);
                    materials.Add(InventoryChanges.Consume(account, item, quantity));
                    remaining -= quantity;
                    if (remaining == 0) break;
                }
            }
            // The original compose scene immediately opens the crafted supply
            // and uses the granted rewards as the contents of the animation.
            var rewards = inventory.Resolve(pool, 1, RandomNumberGenerator.GetInt32)
                .Select(row => new WarReward(row.Type, row.Value, row.Quantity)).ToArray();
            var items = new Dictionary<long, AccountItem>();
            foreach (var reward in rewards)
                foreach (var item in Grant(account, reward)) items[item.InstanceId] = item;
            AchievementEvent.Record(account, AchievementActivity.CombineStoryPieces, theme, difficulty, count);
            var result = respond(account, new(new(rewards, items.Values.ToArray()), materials), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = result.ToJsonString() });
            return result;
        }, cancellationToken);

    public Task<JsonObject?> ComposeAsync(AccountSession session, int theme, int difficulty, long serial, int kind,
        int count, int exchange, string? fingerprint, Func<Account, StoryCombine, long, JsonObject> respond,
        CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : "story:compose:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            if (count < 1 || count > content.StoryComposeMaximum ||
                !content.StoryCompose.TryGetValue((theme, difficulty, kind), out var rule) ||
                !StoryClearProgress.HasCleared(StoryClearProgress.Project(account), rule.RequiredStage)) return null;
            var item = account.Items.SingleOrDefault(row => row.InstanceId == serial);
            var pieces = content.StoryPieceRecipes[(theme, difficulty)].Select(row => row.Item).ToHashSet();
            var amount = (long)rule.MaterialCount * count;
            var cost = (long)rule.Price * count;
            if (item is null || !pieces.Contains(item.ItemId) || item.Quantity < amount ||
                account.Balances.Single(row => row.Resource == "gcoin").Amount < cost) return null;
            var candidates = content.StoryPieceConversion[item.ItemId].ToArray();
            if (candidates.Length == 0 || kind == 2 && !candidates.Any(row => row.Item == exchange)) return null;
            var rewards = new Dictionary<int, int>();
            for (var copy = 0; copy < count; copy++)
            {
                var result = exchange;
                if (kind == 1)
                {
                    var roll = RandomNumberGenerator.GetInt32(1_000_000);
                    result = candidates.First(row => (roll -= row.Weight) < 0).Item;
                }
                rewards[result] = rewards.GetValueOrDefault(result) + rule.ResultCount;
            }
            var changed = InventoryChanges.Consume(account, item, amount);
            CurrencyChanges.Spend(account, "gcoin", cost);
            var grants = rewards.Select(row => new WarReward(100, row.Key, row.Value)).ToArray();
            var response = respond(account, new(new(grants, grants.SelectMany(reward => Grant(account, reward)).ToArray()),
                [changed]), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);
}
