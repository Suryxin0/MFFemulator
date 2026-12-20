using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MFFemulator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllianceDominationMatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AllianceDominationMatches",
                columns: table => new
                {
                    Season = table.Column<int>(type: "INTEGER", nullable: false),
                    FirstAllianceId = table.Column<long>(type: "INTEGER", nullable: false),
                    SecondAllianceId = table.Column<long>(type: "INTEGER", nullable: false),
                    TimeGroup = table.Column<int>(type: "INTEGER", nullable: false),
                    StateJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllianceDominationMatches", x => new { x.Season, x.FirstAllianceId });
                    table.ForeignKey(
                        name: "FK_AllianceDominationMatches_Alliances_FirstAllianceId",
                        column: x => x.FirstAllianceId,
                        principalTable: "Alliances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AllianceDominationMatches_Alliances_SecondAllianceId",
                        column: x => x.SecondAllianceId,
                        principalTable: "Alliances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AllianceDominationMatches_FirstAllianceId",
                table: "AllianceDominationMatches",
                column: "FirstAllianceId");

            migrationBuilder.CreateIndex(
                name: "IX_AllianceDominationMatches_Season_SecondAllianceId",
                table: "AllianceDominationMatches",
                columns: new[] { "Season", "SecondAllianceId" });

            migrationBuilder.CreateIndex(
                name: "IX_AllianceDominationMatches_SecondAllianceId",
                table: "AllianceDominationMatches",
                column: "SecondAllianceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AllianceDominationMatches");
        }
    }
}
