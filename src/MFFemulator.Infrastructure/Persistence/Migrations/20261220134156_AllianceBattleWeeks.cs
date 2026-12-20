using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MFFemulator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllianceBattleWeeks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AllianceBattleWeeks",
                columns: table => new
                {
                    StartedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    StandingsJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllianceBattleWeeks", x => x.StartedAt);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AllianceBattleWeeks");
        }
    }
}
