using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MFFemulator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LocalAllianceAndFriendships : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Alliances",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Country = table.Column<string>(type: "TEXT", nullable: false),
                    Notice = table.Column<string>(type: "TEXT", nullable: false),
                    Emblem = table.Column<string>(type: "TEXT", nullable: false),
                    AutoJoin = table.Column<bool>(type: "INTEGER", nullable: false),
                    JoinShieldLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    JoinGrade = table.Column<int>(type: "INTEGER", nullable: false),
                    LevelExperience = table.Column<long>(type: "INTEGER", nullable: false),
                    ShopExperience = table.Column<long>(type: "INTEGER", nullable: false),
                    Point = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    DisbandedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Alliances", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Friendships",
                columns: table => new
                {
                    FirstAccountId = table.Column<long>(type: "INTEGER", nullable: false),
                    FirstGeneration = table.Column<int>(type: "INTEGER", nullable: false),
                    SecondAccountId = table.Column<long>(type: "INTEGER", nullable: false),
                    SecondGeneration = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestedBy = table.Column<long>(type: "INTEGER", nullable: false),
                    Accepted = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Friendships", x => new { x.FirstAccountId, x.FirstGeneration, x.SecondAccountId, x.SecondGeneration });
                    table.ForeignKey(
                        name: "FK_Friendships_Accounts_FirstAccountId",
                        column: x => x.FirstAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Friendships_Accounts_SecondAccountId",
                        column: x => x.SecondAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AllianceMemberships",
                columns: table => new
                {
                    AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                    Generation = table.Column<int>(type: "INTEGER", nullable: false),
                    AllianceId = table.Column<long>(type: "INTEGER", nullable: false),
                    Role = table.Column<int>(type: "INTEGER", nullable: false),
                    JoinedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    AttendedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    Contribution = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllianceMemberships", x => new { x.AccountId, x.Generation });
                    table.ForeignKey(
                        name: "FK_AllianceMemberships_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AllianceMemberships_Alliances_AllianceId",
                        column: x => x.AllianceId,
                        principalTable: "Alliances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AllianceMemberships_AllianceId_Role",
                table: "AllianceMemberships",
                columns: new[] { "AllianceId", "Role" });

            migrationBuilder.CreateIndex(
                name: "IX_Alliances_Name",
                table: "Alliances",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_Friendships_SecondAccountId_SecondGeneration",
                table: "Friendships",
                columns: new[] { "SecondAccountId", "SecondGeneration" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AllianceMemberships");

            migrationBuilder.DropTable(
                name: "Friendships");

            migrationBuilder.DropTable(
                name: "Alliances");
        }
    }
}
