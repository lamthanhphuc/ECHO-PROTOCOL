using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddDailyToolRentals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DailyRentalLimit",
                table: "ShopItems",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiresAtUtc",
                table: "PurchaseTransactions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiresAtUtc",
                table: "InventoryItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "ShopItems"
                SET "DailyRentalLimit" = CASE WHEN "ItemId" = '12000000-0000-0000-0000-000000000001' THEN 50 ELSE 30 END
                WHERE "Category" = 'TEAM_TOOL';
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShopItems_DailyRentalLimit",
                table: "ShopItems",
                sql: "\"DailyRentalLimit\" IS NULL OR (\"Category\" = 'TEAM_TOOL' AND \"DailyRentalLimit\" BETWEEN 0 AND 100000)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "PurchaseTransactions" WHERE "ExpiresAtUtc" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Daily rental sales exist. Keep the rental expiry columns.';
                    END IF;
                END;
                $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_ShopItems_DailyRentalLimit",
                table: "ShopItems");

            migrationBuilder.DropColumn(
                name: "DailyRentalLimit",
                table: "ShopItems");

            migrationBuilder.DropColumn(
                name: "ExpiresAtUtc",
                table: "PurchaseTransactions");

            migrationBuilder.DropColumn(
                name: "ExpiresAtUtc",
                table: "InventoryItems");
        }
    }
}
