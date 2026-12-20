using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MFFemulator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ZombieSeasonStandings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ZombieStandings",
                columns: table => new
                {
                    Season = table.Column<long>(type: "INTEGER", nullable: false),
                    AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                    Generation = table.Column<int>(type: "INTEGER", nullable: false),
                    Score = table.Column<int>(type: "INTEGER", nullable: false),
                    ScoreStep = table.Column<int>(type: "INTEGER", nullable: false),
                    TopStep = table.Column<int>(type: "INTEGER", nullable: false),
                    ScoredAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Kills = table.Column<int>(type: "INTEGER", nullable: false),
                    Clears = table.Column<int>(type: "INTEGER", nullable: false),
                    ClearsAtLeastTwo = table.Column<int>(type: "INTEGER", nullable: false),
                    ClearsAtLeastThree = table.Column<int>(type: "INTEGER", nullable: false),
                    Claimed = table.Column<string>(type: "TEXT", nullable: false),
                    Team = table.Column<string>(type: "TEXT", nullable: false),
                    Nickname = table.Column<string>(type: "TEXT", nullable: false),
                    Representative = table.Column<long>(type: "INTEGER", nullable: false),
                    RankRewardSettled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZombieStandings", x => new { x.Season, x.AccountId, x.Generation });
                });

            migrationBuilder.CreateIndex(
                name: "IX_ZombieStandings_AccountId_Generation",
                table: "ZombieStandings",
                columns: new[] { "AccountId", "Generation" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ZombieStandings");
        }
    }
}
