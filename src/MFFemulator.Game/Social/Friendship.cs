namespace MFFemulator.Game.Social;

public sealed class Friendship
{
    public long FirstAccountId { get; init; }
    public int FirstGeneration { get; init; }
    public long SecondAccountId { get; init; }
    public int SecondGeneration { get; init; }
    public long RequestedBy { get; init; }
    public bool Accepted { get; set; }

    internal long OtherAccount(long accountId) => FirstAccountId == accountId ? SecondAccountId : FirstAccountId;

    internal static Friendship Request(long accountId, int generation, FriendPlayer target)
    {
        var first = accountId < target.AccountId;
        return new Friendship
        {
            FirstAccountId = first ? accountId : target.AccountId,
            FirstGeneration = first ? generation : target.Generation,
            SecondAccountId = first ? target.AccountId : accountId,
            SecondGeneration = first ? target.Generation : generation,
            RequestedBy = accountId,
        };
    }
}

public sealed record FriendPlayer(long AccountId, int Generation, string? NicknameJson, string? ProfileJson,
    string? AgentJson, string? VipJson, long CreatedAt, long? LastLoginAt);
