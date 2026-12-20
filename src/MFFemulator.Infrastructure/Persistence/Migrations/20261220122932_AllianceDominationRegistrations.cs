using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MFFemulator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllianceDominationRegistrations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AllianceDominationRegistrations",
                columns: table => new
                {
                    AllianceId = table.Column<long>(type: "INTEGER", nullable: false),
                    Season = table.Column<int>(type: "INTEGER", nullable: false),
                    TimeGroup = table.Column<int>(type: "INTEGER", nullable: false),
                    RegisteredAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    WithdrawnAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllianceDominationRegistrations", x => new { x.Season, x.AllianceId });
                    table.ForeignKey(
                        name: "FK_AllianceDominationRegistrations_Alliances_AllianceId",
                        column: x => x.AllianceId,
                        principalTable: "Alliances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AllianceDominationRegistrations_AllianceId",
                table: "AllianceDominationRegistrations",
                column: "AllianceId");

            migrationBuilder.CreateIndex(
                name: "IX_AllianceDominationRegistrations_Season_TimeGroup",
                table: "AllianceDominationRegistrations",
                columns: new[] { "Season", "TimeGroup" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AllianceDominationRegistrations");
        }
    }
}
