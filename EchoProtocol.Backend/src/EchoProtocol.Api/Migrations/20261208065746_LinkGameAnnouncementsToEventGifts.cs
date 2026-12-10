using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class LinkGameAnnouncementsToEventGifts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "EventGiftId",
                table: "GameAnnouncements",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameAnnouncements_EventGiftId",
                table: "GameAnnouncements",
                column: "EventGiftId");

            migrationBuilder.AddForeignKey(
                name: "FK_GameAnnouncements_EventGifts_EventGiftId",
                table: "GameAnnouncements",
                column: "EventGiftId",
                principalTable: "EventGifts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_GameAnnouncements_EventGifts_EventGiftId",
                table: "GameAnnouncements");

            migrationBuilder.DropIndex(
                name: "IX_GameAnnouncements_EventGiftId",
                table: "GameAnnouncements");

            migrationBuilder.DropColumn(
                name: "EventGiftId",
                table: "GameAnnouncements");
        }
    }
}
