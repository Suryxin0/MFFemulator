using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Warzone;

public sealed record WarzonePeer(Account Account, string? Alliance, int? AllianceGrade, long? AllianceExperience);

public sealed record WarzoneFriendlyMatch(WarzonePeer Player, WarzonePeer Opponent);
