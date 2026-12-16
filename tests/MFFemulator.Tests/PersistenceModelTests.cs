using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Tests;

public sealed class PersistenceModelTests
{
    [Fact]
    public void CurrentModelMatchesCommittedMigrationSnapshot()
    {
        // Model comparison requires no connection or database file. Account
        // migration and backup restoration are exercised by existing tests.
        using var db = new GameDbContext(new DbContextOptionsBuilder<GameDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
