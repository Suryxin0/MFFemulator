using System.Text.Json.Nodes;
using System.Globalization;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Alliance;

public sealed record AllianceView(AllianceRecord? Alliance, AllianceMembership? Membership,
    AllianceMemberView[] Members, AllianceMemberView[] Applicants, int Level, int ShopLevel);
public abstract record AllianceAction(long AllianceId);
public sealed record CreateAlliance(string Name, string Country) : AllianceAction(0);
public sealed record ApplyToAlliance(long Id) : AllianceAction(Id);
public sealed record CancelAllianceApplication(long Id) : AllianceAction(Id);
public sealed record DecideAllianceApplication(long Id, long Target, bool Accept) : AllianceAction(Id);
public sealed record WithdrawAlliance(long Id) : AllianceAction(Id);
public sealed record DisbandAlliance(long Id) : AllianceAction(Id);
public sealed record EditAlliance(long Id, string Notice, string Country, bool AutoJoin, int ShieldLevel, int Grade) : AllianceAction(Id);
public sealed record RenameAlliance(long Id, string Name) : AllianceAction(Id);
public sealed record SetAllianceEmblem(long Id, string Emblem) : AllianceAction(Id);
public sealed record SetAllianceMemberRole(long Id, long Target, AllianceRole Role) : AllianceAction(Id);
public sealed record AttendAlliance(long Id) : AllianceAction(Id);
public sealed record DonateToAlliance(long Id, int Gold, long ItemSerial, int Quantity, int ItemId, int ItemType) : AllianceAction(Id);
public sealed record AllianceChange(AllianceView View, IReadOnlyList<WarReward> Rewards, IReadOnlyList<AccountItem> AddedItems,
    InventoryAmount? ConsumedItem = null, long? ChangedMember = null, int AddedPoints = 0, int AddedExperience = 0,
    int AddedShopExperience = 0);

public sealed class AllianceService(IAllianceAccountStore accounts, AllianceContent content,
    RewardInventory inventory, MailboxService mail)
{
    public const string AttendanceFragment = "allianceAttendance";

    public Task<T?> ReadAsync<T>(AccountSession session, long? id,
        Func<Account, AllianceView, long, T> respond, CancellationToken token) where T : class =>
        accounts.ReadAllianceAsync<T>(session, async (account, directory, now, cancel) =>
            respond(account, await ViewAsync(directory, account.Id, id, cancel), now), token);

    public Task<T?> SearchAsync<T>(AccountSession session, string? name, string? country,
        Func<AllianceView[], long, T> respond, CancellationToken token) where T : class =>
        accounts.ReadAllianceAsync<T>(session, async (_, directory, now, cancel) =>
        {
            var records = await directory.ListAsync(name, country, cancel);
            var rows = new List<AllianceView>();
            foreach (var row in records)
            {
                var view = await ViewAsync(directory, null, row.Id, cancel);
                if (view.Members.Any(member => member.Membership.Role == AllianceRole.Leader)) rows.Add(view);
            }
            return respond(rows.ToArray(), now);
        }, token);

    public Task<JsonObject?> ApplyAsync(AccountSession session, AllianceAction action, string? fingerprint,
        Func<Account, AllianceChange, long, JsonObject> respond, CancellationToken token) =>
        accounts.ExecuteAllianceAsync<JsonObject>(session, async (account, directory, receipts, _, now, cancel) =>
        {
            var key = fingerprint is null ? null : $"alliance:{action.GetType().Name}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancel) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            var member = await directory.MembershipAsync(account.Id, cancel);
            var alliance = await directory.FindAsync(action.AllianceId, cancel);
            var change = await ExecuteAsync(account, directory, action, member, alliance, now, cancel);
            if (change is null) return null;
            var response = respond(account, change, now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, token);

    internal async Task<AllianceView> ViewAsync(IAllianceDirectory directory, long? accountId, long? requested,
        CancellationToken token)
    {
        var membership = accountId is long id ? await directory.MembershipAsync(id, token) : null;
        var allianceId = requested ?? membership?.AllianceId;
        if (allianceId is null || await directory.FindAsync(allianceId.Value, token) is not { } alliance)
            return new(null, membership, [], [], 0, 0);
        var members = await directory.MembersAsync(alliance.Id, token);
        return new(alliance, membership, members.Where(row => row.Membership.Role != AllianceRole.Applicant).ToArray(),
            members.Where(row => row.Membership.Role == AllianceRole.Applicant).ToArray(), content.Level(alliance.LevelExperience),
            content.ShopLevel(alliance.ShopExperience));
    }

    private async Task<AllianceChange?> ExecuteAsync(Account account, IAllianceDirectory directory, AllianceAction action,
        AllianceMembership? member, AllianceRecord? alliance, long now, CancellationToken token)
    {
        if (action is CreateAlliance create)
        {
            if (member is { Role: not AllianceRole.Applicant }) return null;
            var id = await directory.NextIdAsync(token);
            alliance = new AllianceRecord { Id = id, Name = create.Name, Country = create.Country, CreatedAt = now };
            directory.Add(alliance);
            Assign(directory, account, member, alliance, AllianceRole.Leader, now);
            CurrencyChanges.Spend(account, "gcoin", content.CreationGold);
            return new(await ViewAsync(directory, account.Id, id, token), [], []);
        }
        if (alliance is null) return null;
        switch (action)
        {
            case ApplyToAlliance:
                if (member is { Role: not AllianceRole.Applicant }) return null;
                Assign(directory, account, member, alliance, alliance.AutoJoin ? AllianceRole.Member : AllianceRole.Applicant, now);
                break;
            case CancelAllianceApplication:
                if (member is not { Role: AllianceRole.Applicant } || member.AllianceId != alliance.Id) return null;
                directory.Remove(member);
                break;
            case DecideAllianceApplication decision:
                if (!CanManage(member, alliance) || await directory.MembershipAsync(decision.Target, token) is not
                    { Role: AllianceRole.Applicant } applicant || applicant.AllianceId != alliance.Id) return null;
                if (decision.Accept) { applicant.Role = AllianceRole.Member; applicant.JoinedAt = now; }
                else directory.Remove(applicant);
                return new(await ViewAsync(directory, account.Id, alliance.Id, token), [], [], ChangedMember: decision.Target);
            case WithdrawAlliance:
                if (member is null || member.AllianceId != alliance.Id || member.Role is AllianceRole.Leader or AllianceRole.Applicant) return null;
                directory.Remove(member);
                return new(await ViewAsync(directory, account.Id, null, token), [], []);
            case DisbandAlliance:
                if (!IsLeader(member, alliance)) return null;
                foreach (var row in await directory.MembersAsync(alliance.Id, token)) directory.Remove(row.Membership);
                alliance.DisbandedAt = now;
                return new(await ViewAsync(directory, account.Id, null, token), [], []);
            case EditAlliance settings:
                if (!IsLeader(member, alliance)) return null;
                (alliance.Notice, alliance.Country, alliance.AutoJoin, alliance.JoinShieldLevel, alliance.JoinGrade) =
                    (settings.Notice, settings.Country, settings.AutoJoin, settings.ShieldLevel, settings.Grade);
                break;
            case RenameAlliance rename:
                if (!IsLeader(member, alliance) || !CurrencyChanges.TrySpendCrystals(account, content.RenameCrystals)) return null;
                alliance.Name = rename.Name;
                break;
            case SetAllianceEmblem emblem:
                if (!IsLeader(member, alliance) || !CurrencyChanges.TrySpendCrystals(account, content.EmblemCrystals)) return null;
                alliance.Emblem = emblem.Emblem;
                break;
            case SetAllianceMemberRole change:
                if (!IsLeader(member, alliance) || await directory.MembershipAsync(change.Target, token) is not
                    { Role: AllianceRole.Member or AllianceRole.Officer } target || target.AllianceId != alliance.Id) return null;
                if (change.Role == AllianceRole.Applicant) directory.Remove(target);
                else target.Role = change.Role;
                if (change.Role == AllianceRole.Leader) member!.Role = AllianceRole.Member;
                return new(await ViewAsync(directory, account.Id, alliance.Id, token), [], [], ChangedMember: target.AccountId);
            case AttendAlliance when IsMember(member, alliance):
                return await AttendAsync(account, directory, alliance, member!, now, token);
            case DonateToAlliance donation when IsMember(member, alliance):
                return await DonateAsync(account, directory, alliance, member!, donation, now, token);
            default:
                return null;
        }
        return new(await ViewAsync(directory, account.Id, alliance.Id, token), [], []);
    }

    private async Task<AllianceChange?> AttendAsync(Account account, IAllianceDirectory directory, AllianceRecord alliance,
        AllianceMembership member, long now, CancellationToken token)
    {
        var view = await ViewAsync(directory, account.Id, alliance.Id, token);
        if (IsToday(member.AttendedAt, now)) return new(view, [], []);
        var previousDay = YesterdayAttendance(view, now);
        var tier = content.Attendance.Last(row => row.RequiredMembers <= previousDay);
        if (!inventory.CanGrantFixed(100, content.Token)) return null;
        member.AttendedAt = now;
        var history = AccountProgressFragments.Read(account, AttendanceFragment) as JsonObject ?? new JsonObject();
        history[DayStart(now).ToString(CultureInfo.InvariantCulture)] = alliance.Id;
        AccountProgressFragments.Save(account, AttendanceFragment, history);
        alliance.LevelExperience = checked(alliance.LevelExperience + tier.Experience);
        alliance.ShopExperience = checked(alliance.ShopExperience + tier.ShopExperience);
        var rewards = new List<WarReward> { new(3, 0, tier.Gold), new(100, content.Token, tier.Tokens) };
        if (CanGrant(tier.Reward)) rewards.Add(tier.Reward);
        else
        {
            var pending = AccountProgressFragments.Read(account, "allianceAttendancePendingRewards") as JsonArray ?? new JsonArray();
            pending.Add(new JsonObject { ["allianceId"] = alliance.Id, ["day"] = DayStart(now),
                ["type"] = tier.Reward.Type, ["value"] = tier.Reward.Value, ["qty"] = tier.Reward.Quantity });
            AccountProgressFragments.Save(account, "allianceAttendancePendingRewards", pending);
        }
        foreach (var reward in rewards)
        {
            if (reward.Type == 300) mail.QueueRandom(account, 1, now, int.MaxValue, reward.Value);
            else mail.QueueNormal(account, 1, now, int.MaxValue, new MailReward(reward.Type, reward.Value, reward.Quantity));
        }
        // The read projection comes from the latest saved records; overlay the newly tracked attendance event.
        var updated = await ViewAsync(directory, account.Id, alliance.Id, token);
        updated = updated with { Members = updated.Members.Select(row => row.Membership.AccountId == account.Id
            ? row with { Attendance = history.ToJsonString() } : row).ToArray() };
        return new(updated, rewards, [],
            AddedExperience: tier.Experience, AddedShopExperience: tier.ShopExperience);
    }

    private async Task<AllianceChange?> DonateAsync(Account account, IAllianceDirectory directory, AllianceRecord alliance,
        AllianceMembership member, DonateToAlliance request, long now, CancellationToken token)
    {
        var gold = request.ItemSerial == 0;
        var rules = gold ? content.GoldDonation : content.MaterialDonation;
        var count = gold ? request.Gold / rules.Gold : request.Quantity / rules.Material;
        if (count <= 0 || (gold ? request.Gold % rules.Gold : request.Quantity % rules.Material) != 0 ||
            !inventory.CanGrantFixed(100, content.Token)) return null;
        InventoryAmount? used = null;
        if (gold) CurrencyChanges.Spend(account, "gcoin", request.Gold);
        else
        {
            var stack = account.Items.SingleOrDefault(row => row.InstanceId == request.ItemSerial);
            if (stack is null || stack.ItemId != request.ItemId || stack.ItemId != content.DonateItem ||
                stack.ItemType != request.ItemType || stack.Quantity < request.Quantity) return null;
            used = InventoryChanges.Consume(account, stack, request.Quantity);
        }
        AchievementEvent.Record(account,
            gold ? AchievementActivity.AllianceGoldDonated : AchievementActivity.AllianceMaterialsDonated,
            amount: gold ? request.Gold : request.Quantity);
        var points = checked(rules.Points * count);
        var experience = checked(rules.Experience * count);
        member.Contribution = checked(member.Contribution + points);
        alliance.Point = checked(alliance.Point + points);
        alliance.LevelExperience = checked(alliance.LevelExperience + experience);
        alliance.ShopExperience = checked(alliance.ShopExperience + experience);
        WarReward[] rewards = [new(100, content.Token, checked(rules.Tokens * count))];
        return new(await ViewAsync(directory, account.Id, alliance.Id, token), rewards, Grant(account, rewards, now), used,
            AddedPoints: points, AddedExperience: experience, AddedShopExperience: experience);
    }

    internal bool CanGrant(WarReward reward) => reward.Type switch
    {
        300 => reward.Quantity == 1 && mail.SupportsRandomPool(reward.Value),
        307 => reward.Quantity == 1 && mail.SupportsSelector(reward.Value),
        _ => inventory.CanGrantFixed(reward.Type, reward.Value),
    };

    internal AccountItem[] Grant(Account account, IEnumerable<WarReward> rewards, long now)
    {
        var items = new Dictionary<long, AccountItem>();
        foreach (var reward in rewards)
        {
            if (reward.Type == 300) mail.QueueRandom(account, 1, now, int.MaxValue, reward.Value);
            else if (reward.Type == 307) mail.QueueSelector(account, reward.Value, now);
            else foreach (var row in inventory.GrantFixed(account, reward.Type, reward.Value, reward.Quantity))
                items[row.InstanceId] = row;
        }
        return items.Values.ToArray();
    }

    public static int TodayAttendance(AllianceView view, long now) =>
        view.Members.Count(member => IsToday(member.Membership.AttendedAt, now));
    public static int YesterdayAttendance(AllianceView view, long now) =>
        view.Members.Count(member => IsToday(member.Membership.AttendedAt, now - 86400) ||
            member.Attendance is { } saved &&
            (long?)JsonNode.Parse(saved)?[DayStart(now - 86400).ToString(CultureInfo.InvariantCulture)] == member.Membership.AllianceId);
    private static bool IsToday(long? value, long now) => value is long time && time >= DayStart(now) && time < NextDay(now);
    public static long DayStart(long now) => (now + 9 * 3600) / 86400 * 86400 - 9 * 3600;
    public static long NextDay(long now) => checked(DayStart(now) + 86400);

    internal static bool IsMember(AllianceMembership? member, AllianceRecord alliance) =>
        member is { Role: not AllianceRole.Applicant } && member.AllianceId == alliance.Id;
    private static bool IsLeader(AllianceMembership? member, AllianceRecord alliance) =>
        member is { Role: AllianceRole.Leader } && member.AllianceId == alliance.Id;
    private static bool CanManage(AllianceMembership? member, AllianceRecord alliance) =>
        member is { Role: AllianceRole.Leader or AllianceRole.Officer } && member.AllianceId == alliance.Id;

    private static void Assign(IAllianceDirectory directory, Account account, AllianceMembership? previous,
        AllianceRecord alliance, AllianceRole role, long now)
    {
        if (previous is null)
            directory.Add(new AllianceMembership { AccountId = account.Id, Generation = account.Generation,
                AllianceId = alliance.Id, Role = role, JoinedAt = now });
        else (previous.AllianceId, previous.Role, previous.JoinedAt) = (alliance.Id, role, now);
    }
}
