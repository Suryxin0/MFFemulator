using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Social;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class FriendshipRequests(ActiveFriendships friendships, FriendshipContent content, FriendshipPoints points)
{
    public Task<JsonObject?> HandleAsync(AccountSession session, string operation, IReadOnlyDictionary<string, string> fields,
        CancellationToken token)
    {
        var key = fields.ContainsKey("cKey") ? $"friends:{operation}:{MutationFingerprint.For(fields)}" : null;
        var target = ParseId(fields.GetValueOrDefault("target"));
        return operation switch
        {
            "ListBuddy" => List(FriendListKind.Friends),
            "ListReqBuddy" => List(FriendListKind.Requests),
            "ListSuggestionBuddy" => List(FriendListKind.Suggestions),
            "SearchUID" when ParseName(fields.GetValueOrDefault("targetNick")) is { } name =>
                friendships.SearchAsync(session, name, (peer, now) => Reply(now, peer is null ? new() :
                    new() { ["targetUser"] = PublicSummary(peer) }), token),
            "ReqBuddy" when target is { } id => Change([id], FriendChange.Request, "buddy", false),
            "ReqBuddyAll" when ParseIds(fields.GetValueOrDefault("targetUIDs")) is { } ids =>
                Change(ids, FriendChange.Request, "buddy", true),
            "AcceptBuddy" when target is { } id && fields.GetValueOrDefault("deny") is "0" or "1" =>
                IsSet(fields["deny"]) ? Change([id], FriendChange.Refuse, "deny", false) : Change([id], FriendChange.Accept, "add", false),
            "AcceptBuddyAll" when fields.GetValueOrDefault("deny") is "0" or "1" &&
                (fields.GetValueOrDefault("targetUIDs") is null || ParseIds(fields["targetUIDs"]) is not null) =>
                IsSet(fields["deny"]) ? Change(ParseIds(fields.GetValueOrDefault("targetUIDs")), FriendChange.Refuse, "deny", true) :
                    Change(ParseIds(fields.GetValueOrDefault("targetUIDs")), FriendChange.Accept, "add", true),
            "DeleteBuddy" when target is { } id => friendships.DeleteAsync(session, id, key,
                (removed, now) => Reply(now, new() { ["deleteBuddy"] = removed.AccountId, ["deleteBuddyCount"] = removed.DeleteCount }), token),
            "ViewBuddyInfo" when ParseId(fields.GetValueOrDefault("buddyUID")) is { } id =>
                friendships.VisitAsync(session, id, FriendProfileResponses.Project, token),
            "GiveBuddyPoint" or "GetBuddyPoint" when (target ?? (fields.GetValueOrDefault("target") == "-1" ? -1 : null)) is { } id =>
                points.TransferAsync(session, id, operation == "GetBuddyPoint", key,
                    (result, now) => PointReply(now, operation == "GetBuddyPoint", result), token),
            _ => Task.FromResult<JsonObject?>(null),
        };

        Task<JsonObject?> List(FriendListKind kind) => friendships.ReadListsAsync(session, kind, content.RecommendationLimit,
            (lists, now) => Reply(now, kind switch
            {
                FriendListKind.Friends => new() { ["buddies"] = ProjectList(lists.Friends, lists.PointStatuses) },
                FriendListKind.Requests => new() { ["reqBuddy"] = ProjectList(lists.Requests), ["suggestion"] = ProjectList(lists.Suggestions) },
                _ => new() { ["suggestion"] = ProjectList(lists.Suggestions) },
            }), token);

        Task<JsonObject?> Change(long[]? targets, FriendChange change, string field, bool bulk) =>
            friendships.ChangeAsync(session, targets, change, key, (affected, now) =>
                bulk ? Reply(now, affected.Length == 0 ? new() : new() { [field] = string.Join(',', affected) }) :
                affected.Length == 0 ? null : Reply(now, new() { [field] = affected[0] }), token);
    }

    private static JsonObject PointReply(long now, bool received, FriendPointResult result) => received
        ? Reply(now, new()
        {
            ["friendshipPoint"] = result.Balance, ["getPt"] = result.Earned,
            ["rtb"] = new JsonArray(result.Cleared.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
        })
        : Reply(now, new()
        {
            ["ePt"] = result.Balance,
            ["callUpInfo"] = new JsonArray(result.Statuses.Select(peer => (JsonNode)new JsonObject
            {
                ["uID"] = peer.AccountId, ["ngTime"] = peer.NextSend, ["ntTime"] = 0,
            }).ToArray()),
        });

    private static JsonArray ProjectList(FriendPlayer[] players, IReadOnlyDictionary<long, FriendPointStatus>? statuses = null) =>
        new(players.Select(player =>
        {
            var row = PublicSummary(player);
            if (statuses?.GetValueOrDefault(player.AccountId) is { } points)
            {
                row["ngTime"] = points.NextSend;
                row["p"] = points.Pending;
            }
            return (JsonNode)row;
        }).ToArray());

    private static JsonObject PublicSummary(FriendPlayer player)
    {
        var profile = player.ProfileJson is null ? null : JsonNode.Parse(player.ProfileJson);
        var agent = player.AgentJson is null ? null : JsonNode.Parse(player.AgentJson);
        var vip = player.VipJson is null ? null : JsonNode.Parse(player.VipJson);
        var row = new JsonObject
        {
            ["uID"] = player.AccountId,
            ["nick"] = PlayerProfile.EncodedNickname(player.AccountId, player.NicknameJson),
            ["regTime"] = player.CreatedAt,
            ["hID"] = profile?["repHeroId"]?.DeepClone(),
            ["repIconId"] = profile?["repIconId"]?.DeepClone(),
            ["sLv"] = profile?["sLv"]?.DeepClone(),
            ["aglv"] = agent?["aglv"]?.DeepClone(),
            ["aggr"] = agent?["aggr"]?.DeepClone(),
        };
        if (player.LastLoginAt is { } loginAt) row["llTime"] = loginAt;
        if (vip is JsonObject && vip["vl"] is { } level) row["vl"] = level.DeepClone();
        return row;
    }

    private static long? ParseId(string? text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;

    private static long[]? ParseIds(string? text)
    {
        if (text is null) return null;
        var ids = new List<long>();
        foreach (var value in text.Split(','))
        {
            if (ParseId(value) is not { } id) return null;
            ids.Add(id);
        }
        return ids.Distinct().ToArray();
    }

    private static string? ParseName(string? encoded)
    {
        if (encoded is null) return null;
        try { return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return null; }
        catch (DecoderFallbackException) { return null; }
    }
}
