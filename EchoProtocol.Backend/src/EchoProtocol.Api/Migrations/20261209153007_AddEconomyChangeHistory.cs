using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddEconomyChangeHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "AdminModerationActions"
                    ADD COLUMN IF NOT EXISTS "EconomyAfterJson" text,
                    ADD COLUMN IF NOT EXISTS "EconomyBeforeJson" text;
                CREATE INDEX IF NOT EXISTS "IX_AdminModerationActions_Action_CreatedAtUtc_Id"
                    ON "AdminModerationActions" ("Action", "CreatedAtUtc", "Id");

                -- Copy only facts already stored by old writers, including edits made during a rollback.
                INSERT INTO "AdminModerationActions" ("Id", "TargetId", "Action", "AdminUserId", "Reason", "CreatedAtUtc", "EconomyAfterJson")
                SELECT gen_random_uuid(), r."Id", 'REWARD_SAVE', r."UpdatedByUserId", '', r."EffectiveAtUtc",
                    (SELECT jsonb_object_agg(lower(left(key, 1)) || substring(key, 2), value)
                     FROM jsonb_each(to_jsonb(r) - ARRAY['Id', 'UpdatedByUserId', 'EffectiveAtUtc']))::text
                FROM "RewardConfigurations" r
                WHERE r."Id" = 'c7e0137e-2484-4c88-9d7b-2161c6e15cef'
                  AND r."UpdatedByUserId" <> '00000000-0000-0000-0000-000000000000'
                  AND r."EffectiveAtUtc" > TIMESTAMPTZ '0001-01-01 00:00:00+00'
                  AND NOT EXISTS (SELECT 1 FROM "AdminModerationActions" a
                                  WHERE a."TargetId" = r."Id" AND a."Action" = 'REWARD_SAVE'
                                    AND a."CreatedAtUtc" = r."EffectiveAtUtc");

                INSERT INTO "AdminModerationActions" ("Id", "TargetId", "Action", "AdminUserId", "Reason", "CreatedAtUtc", "EconomyAfterJson")
                SELECT gen_random_uuid(), b."Id", 'SHOP_SALE_BATCH_NEW', b."CreatedBy", '', b."CreatedAtUtc",
                    jsonb_build_object('quantity', b."Quantity", 'soldCount', 0, 'startsAtUtc', b."StartsAtUtc",
                        'endsAtUtc', b."EndsAtUtc", 'returnToRegularSale',
                        CASE WHEN b."EndedEarlyAtUtc" IS NULL THEN b."ReturnToRegularSale" END)::text
                FROM "ShopSaleBatches" b
                WHERE NOT EXISTS (SELECT 1 FROM "AdminModerationActions" a
                                  WHERE a."TargetId" = b."Id" AND a."Action" = 'SHOP_SALE_BATCH_NEW');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Retain the immutable snapshots. Old writers can still insert audit rows because both columns are nullable.
        }
    }
}
