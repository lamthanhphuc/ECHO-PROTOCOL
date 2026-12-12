using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddGameClientQuality : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GameClientQualityWindows",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    WindowId = table.Column<Guid>(type: "uuid", nullable: false),
                    BuildId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    HostFrames = table.Column<int>(type: "integer", nullable: false),
                    HostMilliseconds = table.Column<int>(type: "integer", nullable: false),
                    ClientFrames = table.Column<int>(type: "integer", nullable: false),
                    ClientMilliseconds = table.Column<int>(type: "integer", nullable: false),
                    PingSamples = table.Column<int>(type: "integer", nullable: false),
                    PingMilliseconds = table.Column<int>(type: "integer", nullable: false),
                    JoinAttempts = table.Column<int>(type: "integer", nullable: false),
                    JoinFailures = table.Column<int>(type: "integer", nullable: false),
                    CreateFailures = table.Column<int>(type: "integer", nullable: false),
                    MatchInterruptions = table.Column<int>(type: "integer", nullable: false),
                    ReconnectFailures = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameClientQualityWindows", x => new { x.UserId, x.SessionId, x.WindowId });
                    table.ForeignKey(
                        name: "FK_GameClientQualityWindows_GameClientSessions_UserId_SessionId",
                        columns: x => new { x.UserId, x.SessionId },
                        principalTable: "GameClientSessions",
                        principalColumns: new[] { "UserId", "SessionId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GameClientQualityWindows_RecordedAtUtc_Version",
                table: "GameClientQualityWindows",
                columns: new[] { "RecordedAtUtc", "Version" });

            migrationBuilder.CreateIndex(
                name: "IX_GameClientQualityWindows_UserId_RecordedAtUtc",
                table: "GameClientQualityWindows",
                columns: new[] { "UserId", "RecordedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GameClientQualityWindows");
        }
    }
}
