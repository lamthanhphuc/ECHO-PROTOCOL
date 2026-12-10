using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class CapShopPurchaseLevelAtTwelve : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "ShopItems"
                SET "RequiredLevel" = 12, "UpdatedAtUtc" = CURRENT_TIMESTAMP
                WHERE "RequiredLevel" > 12;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShopItems_RequiredLevel_Cap",
                table: "ShopItems",
                sql: "\"RequiredLevel\" <= 12");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ShopItems_RequiredLevel_Cap",
                table: "ShopItems");
        }
    }
}
