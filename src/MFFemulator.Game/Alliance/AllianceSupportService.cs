using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Alliance;

public abstract record AllianceSupportAction;
public sealed record RequestAllianceSupport(int Material) : AllianceSupportAction;
public sealed record GiveAllianceSupport(long Target, int Material, int Units) : AllianceSupportAction;
public sealed record CloseAllianceSupport(bool Cancel) : AllianceSupportAction;

public sealed record AllianceSupportContribution(long AccountId, string? Nickname, long Hero, int Icon, int Potential, int Quantity);
public sealed record AllianceSupportEntry(long AccountId, int Rule, int Quantity, int Icon);
public sealed record AllianceSupportView(int RequestCount, int SupportCount, IReadOnlyList<AllianceSupportEntry> Requests);
public sealed record AllianceSupportResult(AllianceSupportView View, int? RequestedRule,
    IReadOnlyList<AccountItem> Items, IReadOnlyList<WarReward> Rewards, IReadOnlyList<AllianceSupportContribution> Supporters);

public sealed class AllianceSupportService(IAllianceAccountStore accounts, AllianceService alliances,
    AllianceContent content, RewardInventory inventory)
{
    public const string Fragment = "allianceSupport";

    public Task<T?> ReadAsync<T>(AccountSession session, Func<AllianceSupportView, long, T> respond,
        CancellationToken token) where T : class =>
        accounts.ReadAllianceAsync<T>(session, async (account, directory, now, cancel) =>
            respond((await LoadAsync(account, directory, now, cancel)).View(), now), token);

    public Task<JsonObject?> ExecuteAsync(AccountSession session, AllianceSupportAction action, string? fingerprint,
        Func<AllianceSupportResult, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, directory, receipts, _, now, cancel) =>
        {
            var operation = action switch
            {
                CloseAllianceSupport { Cancel: true } => "cancel",
                CloseAllianceSupport => "receive",
                _ => action.GetType().Name,
            };
            var key = fingerprint is null ? null : $"alliance-support:{operation}:{fingerprint}";
            var state = await LoadAsync(account, directory, now, cancel);
            if (key is not null && await receipts.FindAsync(key, cancel) is { } prior)
            {
                var replay = JsonNode.Parse(prior.ValueJson)!.AsObject();
                var current = respond(new(state.View(), null, [], [], []), now)["desc"]!.AsObject();
                var saved = replay["desc"]!.AsObject();
                foreach (var field in new[] { "dARCnt", "dASCnt", "reqSrtmems" })
                    saved[field] = current[field]?.DeepClone();
                if (saved["updateItemList"] is JsonArray items)
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (items[i] is not JsonObject row || (long?)row["isn"] is not long serial) continue;
                        if (account.Items.SingleOrDefault(item => item.InstanceId == serial) is { } live)
                            items[i] = InventoryChanges.ProjectItem(live);
                        else row["qty"] = 0;
                    }
                }
                replay["now"] = now;
                return replay;
            }

            var outcome = action switch
            {
                RequestAllianceSupport request => Request(state, request),
                GiveAllianceSupport give => Give(state, give),
                CloseAllianceSupport close => Close(state, close.Cancel),
                _ => null,
            };
            if (outcome is null) return null;
            var response = respond(outcome, now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    private AllianceSupportResult? Request(LoadedState state, RequestAllianceSupport action)
    {
        var mine = state.Mine;
        if (state.AllianceId == 0 || mine.Active is not null || mine.Requested >= content.DailyRequests ||
            !content.SupportMaterials.TryGetValue(action.Material, out var material) ||
            !inventory.CanGrantFixed(100, material.Item))
            return null;
        state.Save(state.Account.Id, mine with
        {
            Requested = checked(mine.Requested + 1),
            Active = new PendingRequest(state.AllianceId, material, 0, []),
        });
        return new(state.View(), material.Id, [], [], []);
    }

    private AllianceSupportResult? Give(LoadedState state, GiveAllianceSupport action)
    {
        if (action.Target == state.Account.Id || action.Units <= 0 || state.AllianceId == 0 ||
            !state.Members.ContainsKey(action.Target) || !state.States.TryGetValue(action.Target, out var target) ||
            target.Active is not { } request || request.AllianceId != state.AllianceId || request.Material.Id != action.Material ||
            request.Contributions.Any(row => row.AccountId == state.Account.Id) ||
            action.Units > content.DailySupport - state.Mine.Supported ||
            !inventory.CanGrantFixed(request.Material.Reward.Type, request.Material.Reward.Value) ||
            action.Units > (request.Material.Target - request.Quantity) / request.Material.PerSupport)
            return null;

        var material = request.Material;
        var quantity = checked(action.Units * material.PerSupport);
        var stacks = state.Account.Items.Where(row => row.ItemId == material.Item).OrderBy(row => row.InstanceId).ToArray();
        if (stacks.Sum(row => row.Quantity) < quantity) return null;
        var changes = new List<AccountItem>();
        var remaining = quantity;
        foreach (var stack in stacks)
        {
            if (remaining == 0) break;
            var consumed = (int)Math.Min(remaining, stack.Quantity);
            if (consumed <= 0) continue;
            InventoryChanges.Consume(state.Account, stack, consumed);
            changes.Add(stack);
            remaining -= consumed;
        }

        var officialReward = material.Reward with { Quantity = checked(action.Units * material.Reward.Quantity) };
        changes.AddRange(inventory.GrantFixed(state.Account, officialReward.Type, officialReward.Value, officialReward.Quantity));
        var source = state.Members[state.Account.Id];
        var profile = source.Profile is null ? null : JsonNode.Parse(source.Profile);
        var contributor = new AllianceSupportContribution(state.Account.Id, source.Nickname,
            (long?)profile?["repHeroId"] ?? 0, (int?)profile?["repIconId"] ?? 0, (int?)profile?["pg"] ?? 0, quantity);
        state.Save(action.Target, target with
        {
            Active = request with { Quantity = checked(request.Quantity + quantity), Contributions = [.. request.Contributions, contributor] },
        });
        state.Save(state.Account.Id, state.Mine with { Supported = checked(state.Mine.Supported + action.Units) });
        AchievementEvent.Record(state.Account, AchievementActivity.AllianceMemberSupported, amount: action.Units);
        return new(state.View(), null, changes, [officialReward], []);
    }

    private AllianceSupportResult? Close(LoadedState state, bool cancel)
    {
        if (state.Mine.Active is not { } request)
            return new(state.View(), null, [], [], []);
        var material = request.Material;
        if (!inventory.CanGrantFixed(100, material.Item) ||
            !cancel && request.Quantity < material.Target)
            return null;
        var items = request.Quantity == 0 ? [] : inventory.GrantFixed(state.Account, 100, material.Item, request.Quantity);
        state.Save(state.Account.Id, state.Mine with { Active = null });
        return new(state.View(), null, items, [], request.Contributions);
    }

    private async Task<LoadedState> LoadAsync(Account account, IAllianceDirectory directory, long now, CancellationToken token)
    {
        var alliance = await alliances.ViewAsync(directory, account.Id, null, token);
        var member = alliance.Alliance is { } group && AllianceService.IsMember(alliance.Membership, group);
        var members = member ? alliance.Members.ToDictionary(row => row.Membership.AccountId) : [];
        var fragments = (await directory.SupportStatesAsync(members.Keys.Append(account.Id).Distinct().ToArray(), token))
            .ToDictionary(row => row.AccountId);
        var day = AllianceService.DayStart(now);
        var states = fragments.ToDictionary(row => row.Key, row => Current(row.Value, day));
        return new LoadedState(account, member ? alliance.Alliance!.Id : 0, day, members, fragments, states);
    }

    private static SupportLedger Current(AccountProgress row, long day)
    {
        var saved = JsonSerializer.Deserialize<SupportLedger>(row.ValueJson) ??
            throw new InvalidDataException("Missing Alliance support state.");
        return saved.Day == day ? saved : new(day, 0, 0, saved.Active);
    }

    private sealed record PendingRequest(long AllianceId, AllianceSupportMaterial Material, int Quantity,
        AllianceSupportContribution[] Contributions);
    private sealed record SupportLedger(long Day, int Requested, int Supported, PendingRequest? Active);
    private sealed class LoadedState(Account account, long allianceId, long day,
        Dictionary<long, AllianceMemberView> members, Dictionary<long, AccountProgress> fragments, Dictionary<long, SupportLedger> states)
    {
        public Account Account => account;
        public long AllianceId => allianceId;
        public Dictionary<long, AllianceMemberView> Members => members;
        public Dictionary<long, SupportLedger> States => states;
        public SupportLedger Mine => states.GetValueOrDefault(account.Id) ?? new(day, 0, 0, null);

        public void Save(long owner, SupportLedger state)
        {
            if (fragments.TryGetValue(owner, out var fragment))
                fragment.ValueJson = JsonSerializer.Serialize(state);
            else
            {
                if (owner != account.Id) throw new InvalidOperationException("An Alliance support transfer has no request owner.");
                var added = new AccountProgress { AccountId = owner, Name = Fragment, ValueJson = JsonSerializer.Serialize(state) };
                account.Progress.Add(added);
                fragments.Add(owner, added);
            }
            states[owner] = state;
        }

        public AllianceSupportView View()
        {
            var visible = new List<AllianceSupportEntry>();
            foreach (var (owner, state) in states.OrderBy(entry => entry.Key))
            {
                if (state.Active is not { } request || owner != account.Id &&
                    (request.AllianceId != allianceId || request.Contributions.Any(row => row.AccountId == account.Id)))
                    continue;
                var profile = members.GetValueOrDefault(owner)?.Profile;
                var icon = profile is null ? 0 : (int?)JsonNode.Parse(profile)?["repIconId"] ?? 0;
                visible.Add(new(owner, request.Material.Id, request.Quantity, icon));
            }
            return new(Mine.Requested, Mine.Supported, visible);
        }
    }
}
