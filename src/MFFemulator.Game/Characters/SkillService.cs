using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Characters;

public sealed record SkillContent(JsonObject Response, IReadOnlyDictionary<string, SkillUpgrade> Transitions)
{
    public static SkillContent Load(string path) => JsonSerializer.Deserialize<SkillContent>(
        File.ReadAllText(path), JsonSerializerOptions.Web) ?? throw new InvalidDataException("Skill content is empty.");
}

public sealed record SkillUpgrade(int Before, int After, int HeroGroupId, long CoinCost, int RequiredHeroLevel);

// Migrated from hero_skill_transaction.prepare_hero_skill_enhancement and
// account_store._enhance_skill. Ordinary no-material transitions only; legacy
// invalid/restriction branches and cross-account captured progress are not copied.
public sealed class SkillService(IGameAccountStore accounts, SkillContent content)
{
    public Task<JsonObject?> EnhanceAsync(AccountSession session, IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken = default) => accounts.ExecuteAsync<JsonObject>(session, (account, now) =>
    {
        if (!parameters.TryGetValue("heroID", out var heroText) || !long.TryParse(heroText, out var heroId)
            || !parameters.TryGetValue("heroGroupID", out var groupText) || !int.TryParse(groupText, out var groupId)
            || !parameters.TryGetValue("skillIDs", out var transitionKey)
            || !TryResolveUpgrade(transitionKey, out var upgrade)) return null;
        if (upgrade.HeroGroupId != groupId) return null;
        var receiptFragment = account.Progress.SingleOrDefault(x => x.Name == "skillReceipts");
        var receipts = receiptFragment is null ? new JsonObject() : JsonNode.Parse(receiptFragment.ValueJson)!.AsObject();
        // A skill transition is irreversible: retry identity follows the old
        // hero+transition mapping, independent of refreshed cKey/session values.
        var key = $"{heroId}:{transitionKey}";
        if (receipts[key] is { } previous) return previous.DeepClone().AsObject();
        var hero = account.Characters.SingleOrDefault(x => x.CharacterId == heroId);
        if (hero is null) return null;
        var details = JsonNode.Parse(hero.DetailsJson)!.AsObject();
        var skills = details["skill"]!.AsArray();
        var index = skills.Select((value, i) => (value, i)).Where(x => x.value!.GetValue<int>() == upgrade.Before)
            .Select(x => (int?)x.i).SingleOrDefault();
        if (index is null) return null;
        skills[index.Value] = upgrade.After;
        hero.DetailsJson = details.ToJsonString();
        var coin = account.Balances.Single(x => x.Resource == "gcoin");
        coin.Amount -= upgrade.CoinCost;
        var response = content.Response.DeepClone().AsObject();
        response["now"] = now;
        var desc = response["desc"]!.AsObject();
        desc["skill"] = skills.DeepClone();
        desc["coin"] = coin.Amount;
        var ugi = JsonNode.Parse(account.Progress.Single(x => x.Name == "ugi").ValueJson)!.AsObject();
        foreach (var balance in account.Balances) ugi[balance.Resource] = balance.Amount;
        desc["ugi"] = ugi;
        receipts[key] = response.DeepClone();
        if (receiptFragment is null)
            account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "skillReceipts", ValueJson = receipts.ToJsonString() });
        else receiptFragment.ValueJson = receipts.ToJsonString();
        return response;
    }, cancellationToken);

    private bool TryResolveUpgrade(string transitionKey, out SkillUpgrade upgrade)
    {
        upgrade = default!;
        try
        {
            var pair = Encoding.ASCII.GetString(Convert.FromBase64String(transitionKey)).Split('-');
            if (pair.Length != 2 || !int.TryParse(pair[0], out var before) || !int.TryParse(pair[1], out var target)
                || before == target || before / 100 != target / 100) return false;
            var current = before;
            var totalCost = 0L;
            var requiredLevel = 0;
            var group = 0;
            var visited = new HashSet<int>();
            while (current != target && visited.Add(current))
            {
                var edges = content.Transitions.Values.Where(x => x.Before == current).Take(2).ToArray();
                if (edges.Length != 1 || edges[0].After > target || (edges[0].HeroGroupId != 0
                    && group != 0 && edges[0].HeroGroupId != group)) return false;
                var edge = edges[0];
                group = edge.HeroGroupId;
                totalCost = checked(totalCost + edge.CoinCost);
                requiredLevel = Math.Max(requiredLevel, edge.RequiredHeroLevel);
                current = edge.After;
            }
            if (current != target || group == 0) return false;
            upgrade = new SkillUpgrade(before, target, group, totalCost, requiredLevel);
            return true;
        }
        catch (FormatException) { return false; }
        catch (OverflowException) { return false; }
    }
}
