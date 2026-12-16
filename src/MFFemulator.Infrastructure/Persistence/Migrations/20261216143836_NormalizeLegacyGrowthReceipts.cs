using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MFFemulator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeLegacyGrowthReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // An older release may already have applied HeroGrowthReceipts
            // before new operation names were added to its JSON import list.
            // Never edit that release's migration again. Keep unknown values
            // and conflicting copies in JSON rather than silently discarding.
            migrationBuilder.Sql("""
                INSERT INTO HeroGrowthReceipts (AccountId, Generation, RequestKey, ValueJson)
                SELECT p.AccountId, a.Generation, j.key, j.value
                FROM Progress p JOIN Accounts a ON a.Id = p.AccountId, json_each(p.ValueJson) j
                WHERE p.Name = 'heroGrowthReceipts' AND j.type = 'object'
                  AND json_extract(j.value, '$.operation') IN
                    ('summon','rank','mastery','chip','equipment','equipmentAuto','equipmentOption',
                     'heroAttribute','heroAttributeTicket','potentialOpen','potentialEnhance','potentialLevel','tier')
                  AND NOT EXISTS (SELECT 1 FROM HeroGrowthReceipts r
                    WHERE r.AccountId = p.AccountId AND r.Generation = a.Generation AND r.RequestKey = j.key);
                UPDATE Progress AS p SET ValueJson = (
                    SELECT json_group_object(j.key, json(CASE j.type
                        WHEN 'text' THEN json_quote(j.value) WHEN 'null' THEN 'null'
                        WHEN 'true' THEN 'true' WHEN 'false' THEN 'false' ELSE j.value END))
                    FROM json_each(p.ValueJson) j
                    WHERE NOT EXISTS (SELECT 1 FROM HeroGrowthReceipts r JOIN Accounts a ON a.Id = r.AccountId
                        WHERE r.AccountId = p.AccountId AND r.Generation = a.Generation AND r.RequestKey = j.key
                          AND j.type = 'object' AND json(r.ValueJson) = json(j.value)))
                WHERE p.Name = 'heroGrowthReceipts';
                DELETE FROM Progress WHERE Name = 'heroGrowthReceipts' AND ValueJson = '{}';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // No schema changes. Existing readers already support this table;
            // its original Down migration returns all receipts to legacy JSON.
        }
    }
}
