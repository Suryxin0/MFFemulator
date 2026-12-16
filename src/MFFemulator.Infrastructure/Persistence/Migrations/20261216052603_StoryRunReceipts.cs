using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MFFemulator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StoryRunReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "StoryRuns",
                columns: table => new
                {
                    AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                    Generation = table.Column<int>(type: "INTEGER", nullable: false),
                    GameKey = table.Column<string>(type: "TEXT", nullable: false),
                    StageId = table.Column<int>(type: "INTEGER", nullable: false),
                    ValueJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoryRuns", x => new { x.AccountId, x.Generation, x.GameKey });
                    table.ForeignKey(
                        name: "FK_StoryRuns_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StoryStarts",
                columns: table => new
                {
                    AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                    Generation = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestKey = table.Column<string>(type: "TEXT", nullable: false),
                    GameKey = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoryStarts", x => new { x.AccountId, x.Generation, x.RequestKey });
                    table.ForeignKey(
                        name: "FK_StoryStarts_StoryRuns_AccountId_Generation_GameKey",
                        columns: x => new { x.AccountId, x.Generation, x.GameKey },
                        principalTable: "StoryRuns",
                        principalColumns: new[] { "AccountId", "Generation", "GameKey" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StoryRuns_AccountId_Generation_StageId",
                table: "StoryRuns",
                columns: new[] { "AccountId", "Generation", "StageId" });

            migrationBuilder.CreateIndex(
                name: "IX_StoryStarts_AccountId_Generation_GameKey",
                table: "StoryStarts",
                columns: new[] { "AccountId", "Generation", "GameKey" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Rehydrate current-generation rows before dropping tables. Keep
            // legacy JSON if data conversion has not run, and preserve unknown
            // root/run fields. Full pre-migration backups remain available.
            migrationBuilder.Sql("""
                UPDATE Progress SET ValueJson = json_set(ValueJson,
                    '$.runs', json((SELECT json_group_object(k, json(v)) FROM (
                        SELECT j.key AS k, j.value AS v
                        FROM json_each(COALESCE(json_extract(Progress.ValueJson, '$.runs'), '{}')) j
                        WHERE NOT EXISTS (SELECT 1 FROM StoryRuns r JOIN Accounts a
                            ON a.Id = r.AccountId AND a.Generation = r.Generation
                            WHERE r.AccountId = Progress.AccountId AND r.GameKey = j.key)
                        UNION ALL
                        SELECT r.GameKey, r.ValueJson FROM StoryRuns r JOIN Accounts a
                            ON a.Id = r.AccountId AND a.Generation = r.Generation
                            WHERE r.AccountId = Progress.AccountId))),
                    '$.starts', json((SELECT json_group_object(k, v) FROM (
                        SELECT j.key AS k, j.value AS v
                        FROM json_each(COALESCE(json_extract(Progress.ValueJson, '$.starts'), '{}')) j
                        WHERE NOT EXISTS (SELECT 1 FROM StoryStarts s JOIN Accounts a
                            ON a.Id = s.AccountId AND a.Generation = s.Generation
                            WHERE s.AccountId = Progress.AccountId AND s.RequestKey = j.key)
                        UNION ALL
                        SELECT s.RequestKey, s.GameKey FROM StoryStarts s JOIN Accounts a
                            ON a.Id = s.AccountId AND a.Generation = s.Generation
                            WHERE s.AccountId = Progress.AccountId))))
                WHERE Name = 'story';
                """);
            migrationBuilder.DropTable(
                name: "StoryStarts");

            migrationBuilder.DropTable(
                name: "StoryRuns");
        }
    }
}
