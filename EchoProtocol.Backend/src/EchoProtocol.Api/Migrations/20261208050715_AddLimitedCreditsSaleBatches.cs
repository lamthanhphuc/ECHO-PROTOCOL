using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddLimitedCreditsSaleBatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ShopSaleBatchId",
                table: "PurchaseTransactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ShopSaleBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ShopItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    SoldCount = table.Column<int>(type: "integer", nullable: false),
                    StartsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShopSaleBatches", x => x.Id);
                    table.CheckConstraint("CK_ShopSaleBatches_Stock", "\"Quantity\" > 0 AND \"SoldCount\" >= 0 AND \"SoldCount\" <= \"Quantity\"");
                    table.CheckConstraint("CK_ShopSaleBatches_Time", "\"EndsAtUtc\" > \"StartsAtUtc\"");
                    table.ForeignKey(
                        name: "FK_ShopSaleBatches_ShopItems_ShopItemId",
                        column: x => x.ShopItemId,
                        principalTable: "ShopItems",
                        principalColumn: "ItemId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseTransactions_ShopSaleBatchId",
                table: "PurchaseTransactions",
                column: "ShopSaleBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_ShopSaleBatches_ShopItemId_StartsAtUtc",
                table: "ShopSaleBatches",
                columns: new[] { "ShopItemId", "StartsAtUtc" });

            migrationBuilder.AddForeignKey(
                name: "FK_PurchaseTransactions_ShopSaleBatches_ShopSaleBatchId",
                table: "PurchaseTransactions",
                column: "ShopSaleBatchId",
                principalTable: "ShopSaleBatches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PurchaseTransactions_ShopSaleBatches_ShopSaleBatchId",
                table: "PurchaseTransactions");

            migrationBuilder.DropTable(
                name: "ShopSaleBatches");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseTransactions_ShopSaleBatchId",
                table: "PurchaseTransactions");

            migrationBuilder.DropColumn(
                name: "ShopSaleBatchId",
                table: "PurchaseTransactions");
        }
    }
}
