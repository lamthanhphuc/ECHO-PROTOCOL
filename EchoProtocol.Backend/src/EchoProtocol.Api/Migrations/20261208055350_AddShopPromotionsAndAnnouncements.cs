using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddShopPromotionsAndAnnouncements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "OriginalPriceAtPurchase",
                table: "PurchaseTransactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ShopPromotionId",
                table: "PurchaseTransactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "GameAnnouncements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TitleVi = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TitleEn = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    BodyVi = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    BodyEn = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    StartsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameAnnouncements", x => x.Id);
                    table.CheckConstraint("CK_GameAnnouncements_Timing", "\"EndsAtUtc\" > \"StartsAtUtc\"");
                });

            migrationBuilder.CreateTable(
                name: "ShopPromotions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ShopItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Price = table.Column<int>(type: "integer", nullable: false),
                    StartsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShopPromotions", x => x.Id);
                    table.CheckConstraint("CK_ShopPromotions_Price", "\"Price\" BETWEEN 0 AND 1000000");
                    table.CheckConstraint("CK_ShopPromotions_Timing", "\"EndsAtUtc\" > \"StartsAtUtc\"");
                    table.ForeignKey(
                        name: "FK_ShopPromotions_ShopItems_ShopItemId",
                        column: x => x.ShopItemId,
                        principalTable: "ShopItems",
                        principalColumn: "ItemId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GameAnnouncementReads",
                columns: table => new
                {
                    AnnouncementId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ReadAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameAnnouncementReads", x => new { x.AnnouncementId, x.UserId, x.Version });
                    table.ForeignKey(
                        name: "FK_GameAnnouncementReads_GameAnnouncements_AnnouncementId",
                        column: x => x.AnnouncementId,
                        principalTable: "GameAnnouncements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_GameAnnouncementReads_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseTransactions_ShopPromotionId",
                table: "PurchaseTransactions",
                column: "ShopPromotionId");

            migrationBuilder.CreateIndex(
                name: "IX_GameAnnouncementReads_UserId",
                table: "GameAnnouncementReads",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_ShopPromotions_ShopItemId_StartsAtUtc",
                table: "ShopPromotions",
                columns: new[] { "ShopItemId", "StartsAtUtc" });

            migrationBuilder.AddForeignKey(
                name: "FK_PurchaseTransactions_ShopPromotions_ShopPromotionId",
                table: "PurchaseTransactions",
                column: "ShopPromotionId",
                principalTable: "ShopPromotions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PurchaseTransactions_ShopPromotions_ShopPromotionId",
                table: "PurchaseTransactions");

            migrationBuilder.DropTable(
                name: "GameAnnouncementReads");

            migrationBuilder.DropTable(
                name: "ShopPromotions");

            migrationBuilder.DropTable(
                name: "GameAnnouncements");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseTransactions_ShopPromotionId",
                table: "PurchaseTransactions");

            migrationBuilder.DropColumn(
                name: "OriginalPriceAtPurchase",
                table: "PurchaseTransactions");

            migrationBuilder.DropColumn(
                name: "ShopPromotionId",
                table: "PurchaseTransactions");
        }
    }
}
