using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddEventGifts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_WalletTransactions_Amount_ByType",
                table: "WalletTransactions");

            migrationBuilder.CreateTable(
                name: "EventGifts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TitleVi = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TitleEn = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Credits = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    ClaimedCount = table.Column<int>(type: "integer", nullable: false),
                    StartsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EventGifts", x => x.Id);
                    table.CheckConstraint("CK_EventGifts_Credits", "\"Credits\" BETWEEN 1 AND 10000");
                    table.CheckConstraint("CK_EventGifts_Quantity", "\"ClaimedCount\" BETWEEN 0 AND \"Quantity\" AND \"Quantity\" BETWEEN 1 AND 100000");
                    table.CheckConstraint("CK_EventGifts_Timing", "\"EndsAtUtc\" > \"StartsAtUtc\"");
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_WalletTransactions_Amount_ByType",
                table: "WalletTransactions",
                sql: "(\"Type\" IN ('MATCH_REWARD', 'PAYMENT_FULFILLMENT', 'ADMIN_GRANT') AND \"Amount\" >= 0) OR (\"Type\" = 'PURCHASE' AND \"Amount\" <= 0) OR (\"Type\" = 'EVENT_GIFT' AND \"Amount\" > 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EventGifts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WalletTransactions_Amount_ByType",
                table: "WalletTransactions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WalletTransactions_Amount_ByType",
                table: "WalletTransactions",
                sql: "(\"Type\" IN ('MATCH_REWARD', 'PAYMENT_FULFILLMENT', 'ADMIN_GRANT') AND \"Amount\" >= 0) OR (\"Type\" = 'PURCHASE' AND \"Amount\" <= 0)");
        }
    }
}
