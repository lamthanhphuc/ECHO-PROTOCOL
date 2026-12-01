using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class PinSalvageRunRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SalvageRulesVersion",
                table: "MatchAuthorityBindings",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "MatchResults" AS result
                SET "SalvageReachedLevel" = GREATEST(0,
                    (saved.state ->> 'cycle')::integer - (saved.state ->> 'demoStartDay')::integer
                    + CASE WHEN (saved.state ->> 'completed')::boolean
                        AND (saved.state ->> 'sold')::integer >= (saved.state ->> 'quota')::integer
                        THEN 1 ELSE 0 END)
                FROM (
                    SELECT "MatchId", "StateJson"::jsonb AS state
                    FROM "SalvageCheckpoints"
                ) AS saved
                WHERE saved."MatchId" = result."MatchId"
                  AND result."SalvageReachedLevel" IS NOT NULL
                  AND saved.state ->> 'version' = '2'
                  AND saved.state ->> 'demoStartDay' ~ '^[1-9][0-9]{0,4}$';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SalvageRulesVersion",
                table: "MatchAuthorityBindings");
        }
    }
}
