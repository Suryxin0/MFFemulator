using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Persistence;

public sealed partial class GameDbContext
{
    public DbSet<AllianceRecord> Alliances => Set<AllianceRecord>();
    public DbSet<AllianceMembership> AllianceMemberships => Set<AllianceMembership>();
    public DbSet<AllianceDominationRegistration> AllianceDominationRegistrations => Set<AllianceDominationRegistration>();
    public DbSet<AllianceBattleWeek> AllianceBattleWeeks => Set<AllianceBattleWeek>();
    public DbSet<AllianceDominationMatch> AllianceDominationMatches => Set<AllianceDominationMatch>();

    private static void ConfigureAlliance(ModelBuilder model)
    {
        var alliance = model.Entity<AllianceRecord>();
        alliance.HasKey(row => row.Id);
        alliance.Property(row => row.Id).ValueGeneratedNever();
        alliance.HasIndex(row => row.Name);

        var member = model.Entity<AllianceMembership>();
        member.HasKey(row => new { row.AccountId, row.Generation });
        member.HasIndex(row => new { row.AllianceId, row.Role });
        member.HasOne<AllianceRecord>().WithMany().HasForeignKey(row => row.AllianceId).OnDelete(DeleteBehavior.Cascade);
        member.HasOne<Account>().WithMany().HasForeignKey(row => row.AccountId).OnDelete(DeleteBehavior.Cascade);

        var registration = model.Entity<AllianceDominationRegistration>();
        registration.HasKey(row => new { row.Season, row.AllianceId });
        registration.HasIndex(row => new { row.Season, row.TimeGroup });
        registration.HasOne<AllianceRecord>().WithMany().HasForeignKey(row => row.AllianceId).OnDelete(DeleteBehavior.Cascade);

        var week = model.Entity<AllianceBattleWeek>();
        week.HasKey(row => row.StartedAt);
        week.Property(row => row.StartedAt).ValueGeneratedNever();

        var match = model.Entity<AllianceDominationMatch>();
        match.HasKey(row => new { row.Season, row.FirstAllianceId });
        match.HasIndex(row => new { row.Season, row.SecondAllianceId });
        match.HasOne<AllianceRecord>().WithMany().HasForeignKey(row => row.FirstAllianceId).OnDelete(DeleteBehavior.Restrict);
        match.HasOne<AllianceRecord>().WithMany().HasForeignKey(row => row.SecondAllianceId).OnDelete(DeleteBehavior.Restrict);
    }
}
