using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Characters;

public sealed record UniformCollectionGroup(int Theme, int Group, IReadOnlyList<int> Uniforms, WarReward Reward);

public sealed record UniformCollectionContent(int SchemaVersion, string SourceVersion, string BundleSha256,
    IReadOnlyDictionary<int, UniformCollectionGroup> Groups)
{
    public static UniformCollectionContent Load(string path, UniformContent uniforms)
    {
        var data = JsonSerializer.Deserialize<UniformCollectionContent>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing uniform collection content.");
        var items = uniforms.Upgrades.Values.Select(row => row.Item).ToHashSet();
        if (data.SchemaVersion != 1 || data.SourceVersion != uniforms.SourceVersion ||
            data.BundleSha256 != uniforms.BundleSha256 || data.Groups.Count == 0 || data.Groups.Any(entry =>
                entry.Key <= 0 || entry.Key != entry.Value.Group || entry.Value.Theme <= 0 ||
                entry.Value.Uniforms.Count == 0 || entry.Value.Uniforms.Distinct().Count() != entry.Value.Uniforms.Count ||
                entry.Value.Uniforms.Any(item => !items.Contains(item)) || entry.Value.Reward.Quantity <= 0 ||
                entry.Value.Reward.Type is not (3 or 4 or 100 or 300 or 307 or 700) ||
                entry.Value.Reward.Type == 700 && (entry.Value.Reward.Quantity != 1 || !items.Contains(entry.Value.Reward.Value))))
            throw new InvalidDataException("Uniform collection rules do not match the current uniforms.");
        return data;
    }
}

public sealed record RegisterUniform(int Group, int RequiredUniform, int HeroGroup, int OwnedUniform);
public sealed record UniformCollectionResult(int Group, bool Claimed = false, WarReward? Reward = null, bool Mailed = false,
    IReadOnlyList<long>? ItemSerials = null, int? CostumeId = null);

public sealed class UniformCollectionService(IHeroGrowthAccountStore accounts, UniformCollectionContent content,
    UniformService uniforms, RewardInventory inventory, MailboxService mailbox)
{
    private const string Entries = "ccList";
    private const string LimitEntries = "ccLimitIDList";

    public static JsonArray Project(Account account) => AccountProgressFragments.Read(account, Entries) as JsonArray ?? new();
    public static JsonNode? ProjectLimits(Account account) => AccountProgressFragments.Read(account, LimitEntries);

    public JsonObject? ProjectCostume(Account account, int itemId, long now) => uniforms.CollectionRewardCostume(account, itemId, now);

    public Task<JsonObject?> RegisterAsync(AccountSession session, string fingerprint, RegisterUniform request,
        Func<Account, UniformCollectionResult, long, JsonObject> project, CancellationToken token) =>
        ExecuteAsync(session, "register", fingerprint, (account, now) => Register(account, request, now), project, token);

    public Task<JsonObject?> ClaimAsync(AccountSession session, string fingerprint, int group,
        Func<Account, UniformCollectionResult, long, JsonObject> project, CancellationToken token) =>
        ExecuteAsync(session, "claim", fingerprint, (account, now) => Claim(account, group, now), project, token);

    private UniformCollectionResult? Register(Account account, RegisterUniform request, long now)
    {
        if (!content.Groups.TryGetValue(request.Group, out var definition) || !definition.Uniforms.Contains(request.RequiredUniform))
            return null;
        var saved = AccountProgressFragments.Read(account, Entries);
        if (saved is not JsonArray && account.Progress.Any(row => row.Name == Entries)) return null;
        var state = saved as JsonArray ?? new JsonArray();
        var row = Row(state, definition.Group);
        var registered = row?["costumeList"] as JsonArray;
        if (registered?.Any(item => Matches(item, request.RequiredUniform)) == true) return new(definition.Group);
        if (!uniforms.MeetsCollectionRequirement(account, request.RequiredUniform, request.HeroGroup, request.OwnedUniform, now))
            return null;
        if (row is null)
        {
            row = new JsonObject
            {
                ["theme"] = definition.Theme, ["group"] = definition.Group, ["isReward"] = false,
                ["costumeList"] = registered = new JsonArray(),
            };
            state.Add(row);
        }
        else if (registered is null) return null;
        registered!.Add(request.RequiredUniform);
        AccountProgressFragments.Save(account, Entries, state);
        return new(definition.Group);
    }

    private UniformCollectionResult? Claim(Account account, int group, long now)
    {
        if (!content.Groups.TryGetValue(group, out var definition)) return null;
        var state = Project(account);
        var row = Row(state, group);
        if (row?["costumeList"] is not JsonArray registered ||
            !definition.Uniforms.All(item => registered.Any(saved => Matches(saved, item)))) return null;
        if (row["isReward"] is not JsonValue stored || !stored.TryGetValue<bool>(out var rewarded)) return null;
        if (rewarded) return new(group, Claimed: true);

        const int mailSource = 1;
        var reward = definition.Reward;
        IReadOnlyList<long>? serials = null;
        var awardedCostume = false;
        switch (reward.Type)
        {
            case 300:
                for (var index = 0; index < reward.Quantity; index++)
                    mailbox.QueueRandom(account, mailSource, now, int.MaxValue, reward.Value);
                break;
            case 307:
                for (var index = 0; index < reward.Quantity; index++)
                    mailbox.QueueItemSelector(account, mailSource, now, int.MaxValue, reward.Value);
                break;
            case 700:
                if (!uniforms.TryGrantCollectionReward(account, reward.Value, now, out awardedCostume)) return null;
                break;
            default:
                serials = inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity).Select(item => item.InstanceId).ToArray();
                break;
        }
        row["isReward"] = true;
        AccountProgressFragments.Save(account, Entries, state);
        return new(group, true, reward.Type == 700 && !awardedCostume ? null : reward,
            reward.Type is 300 or 307, serials, awardedCostume ? reward.Value : null);
    }

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string fingerprint,
        Func<Account, long, UniformCollectionResult?> mutate, Func<Account, UniformCollectionResult, long, JsonObject> project,
        CancellationToken token) => accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancel) =>
        {
            var key = $"uniform-collection:{operation}:{fingerprint}";
            if (await receipts.FindAsync(key, cancel) is { } previous)
            {
                var recorded = JsonSerializer.Deserialize<UniformCollectionResult>(previous.ValueJson, JsonSerializerOptions.Web)!;
                return project(account, recorded, now);
            }
            if (mutate(account, now) is not { } result) return null;
            receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
            return project(account, result, now);
        }, token);

    private static JsonObject? Row(JsonArray state, int group) =>
        state.OfType<JsonObject>().FirstOrDefault(row => Matches(row["group"], group));

    private static bool Matches(JsonNode? node, int id) => node is JsonValue value && value.TryGetValue<int>(out var saved) && saved == id;
}
