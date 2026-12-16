using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MFFemulator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HeroGrowthReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HeroGrowthReceipts",
                columns: table => new
                {
                    AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                    Generation = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestKey = table.Column<string>(type: "TEXT", nullable: false),
                    ValueJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HeroGrowthReceipts", x => new { x.AccountId, x.Generation, x.RequestKey });
                    table.ForeignKey(
                        name: "FK_HeroGrowthReceipts_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
            migrationBuilder.Sql("""
                INSERT INTO HeroGrowthReceipts (AccountId, Generation, RequestKey, ValueJson)
                SELECT p.AccountId, a.Generation, j.key, j.value
                FROM Progress p JOIN Accounts a ON a.Id = p.AccountId, json_each(p.ValueJson) j
                WHERE p.Name = 'heroGrowthReceipts' AND j.type = 'object'
                  AND json_extract(j.value, '$.operation') IN ('summon','rank','mastery','chip','equipment','equipmentAuto','equipmentOption','heroAttribute','heroAttributeTicket','potentialOpen','potentialEnhance','potentialLevel','tier');
                UPDATE Progress AS p SET ValueJson = (
                    SELECT json_group_object(j.key, json(CASE j.type
                        WHEN 'text' THEN json_quote(j.value) WHEN 'null' THEN 'null'
                        WHEN 'true' THEN 'true' WHEN 'false' THEN 'false' ELSE j.value END))
                    FROM json_each(p.ValueJson) j
                    WHERE NOT EXISTS (SELECT 1 FROM HeroGrowthReceipts r JOIN Accounts a ON a.Id = r.AccountId
                        WHERE r.AccountId = p.AccountId AND r.Generation = a.Generation AND r.RequestKey = j.key))
                WHERE p.Name = 'heroGrowthReceipts';
                DELETE FROM Progress WHERE Name = 'heroGrowthReceipts' AND ValueJson = '{}';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                WITH receipts AS (
                    SELECT r.AccountId, r.RequestKey AS key, r.ValueJson AS value
                    FROM HeroGrowthReceipts r JOIN Accounts a ON a.Id = r.AccountId AND a.Generation = r.Generation
                ), combined AS (
                    SELECT AccountId, key, value FROM receipts
                    UNION ALL
                    SELECT p.AccountId, j.key, CASE j.type
                        WHEN 'text' THEN json_quote(j.value) WHEN 'null' THEN 'null'
                        WHEN 'true' THEN 'true' WHEN 'false' THEN 'false' ELSE j.value END
                    FROM Progress p, json_each(p.ValueJson) j
                    WHERE p.Name = 'heroGrowthReceipts'
                      AND NOT EXISTS (SELECT 1 FROM receipts r WHERE r.AccountId = p.AccountId AND r.key = j.key)
                )
                INSERT INTO Progress (AccountId, Name, ValueJson)
                SELECT AccountId, 'heroGrowthReceipts', json_group_object(key, json(value))
                FROM combined GROUP BY AccountId
                ON CONFLICT (AccountId, Name) DO UPDATE SET ValueJson = excluded.ValueJson;
                """);
            migrationBuilder.DropTable(
                name: "HeroGrowthReceipts");
        }
    }
}
