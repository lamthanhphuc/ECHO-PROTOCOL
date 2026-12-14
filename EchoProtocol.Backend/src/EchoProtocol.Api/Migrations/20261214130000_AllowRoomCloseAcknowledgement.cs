using EchoProtocol.Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EchoProtocol.Api.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261214130000_AllowRoomCloseAcknowledgement")]
public sealed class AllowRoomCloseAcknowledgement : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE OR REPLACE FUNCTION prevent_admin_moderation_mutation()
        RETURNS trigger AS $$
        BEGIN
            IF TG_OP = 'UPDATE' THEN
                IF OLD."Action" IN ('KICK_PLAYER', 'CLOSE_ROOM')
                    AND OLD."HostExecutedAtUtc" IS NULL
                    AND NEW."HostExecutedAtUtc" >= OLD."CreatedAtUtc"
                    AND (to_jsonb(NEW) - 'HostExecutedAtUtc') = (to_jsonb(OLD) - 'HostExecutedAtUtc') THEN
                    RETURN NEW;
                END IF;
            END IF;
            RAISE EXCEPTION 'AdminModerationActions are immutable';
        END;
        $$ LANGUAGE plpgsql;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE OR REPLACE FUNCTION prevent_admin_moderation_mutation()
        RETURNS trigger AS $$
        BEGIN
            IF TG_OP = 'UPDATE' THEN
                IF OLD."Action" = 'KICK_PLAYER'
                    AND OLD."HostExecutedAtUtc" IS NULL
                    AND NEW."HostExecutedAtUtc" >= OLD."CreatedAtUtc"
                    AND (to_jsonb(NEW) - 'HostExecutedAtUtc') = (to_jsonb(OLD) - 'HostExecutedAtUtc') THEN
                    RETURN NEW;
                END IF;
            END IF;
            RAISE EXCEPTION 'AdminModerationActions are immutable';
        END;
        $$ LANGUAGE plpgsql;
        """);
}
