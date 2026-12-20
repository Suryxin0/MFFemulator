namespace MFFemulator.Game.Alliance;

public enum AllianceRole { Applicant = -1, Leader = 0, Officer = 10, Member = 20 }

public sealed class AllianceRecord
{
    public long Id { get; set; }
    public required string Name { get; set; }
    public required string Country { get; set; }
    public string Notice { get; set; } = "";
    public string Emblem { get; set; } = "";
    public bool AutoJoin { get; set; }
    public int JoinShieldLevel { get; set; }
    public int JoinGrade { get; set; }
    public long LevelExperience { get; set; }
    public long ShopExperience { get; set; }
    public long Point { get; set; }
    public long CreatedAt { get; set; }
    public long? DisbandedAt { get; set; }
}

public sealed class AllianceMembership
{
    public long AccountId { get; set; }
    public int Generation { get; set; }
    public long AllianceId { get; set; }
    public AllianceRole Role { get; set; }
    public long JoinedAt { get; set; }
    public long? AttendedAt { get; set; }
    public long Contribution { get; set; }
}

public sealed record AllianceMemberView(AllianceMembership Membership, string? Profile, string? Nickname, string? Attendance);

public sealed record AllianceBattleParticipant(long AccountId, long AllianceId, string Name, string Emblem,
    string? Nickname, string ScoreHistory);

public sealed class AllianceBattleWeek
{
    public long StartedAt { get; set; }
    public required string StandingsJson { get; set; }
}

public sealed class AllianceDominationRegistration
{
    public long AllianceId { get; set; }
    public int Season { get; set; }
    public int TimeGroup { get; set; }
    public long RegisteredAt { get; set; }
    public long UpdatedAt { get; set; }
    public long? WithdrawnAt { get; set; }
}

public sealed class AllianceDominationMatch
{
    public int Season { get; set; }
    public long FirstAllianceId { get; set; }
    public long SecondAllianceId { get; set; }
    public int TimeGroup { get; set; }
    public required string StateJson { get; set; }
}
