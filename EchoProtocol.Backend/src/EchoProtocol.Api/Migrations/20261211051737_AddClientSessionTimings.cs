using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddClientSessionTimings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GameClientSessions",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    FirstSeenAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ObservedMilliseconds = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameClientSessions", x => new { x.UserId, x.SessionId });
                    table.ForeignKey(
                        name: "FK_GameClientSessions_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MatchClientTimings",
                columns: table => new
                {
                    MatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AttemptId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FinishedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    DurationMilliseconds = table.Column<int>(type: "integer", nullable: true),
                    ReconnectEvidenceEventId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MatchClientTimings", x => new { x.MatchId, x.UserId, x.AttemptId });
                    table.ForeignKey(
                        name: "FK_MatchClientTimings_MatchAuthorityBindings_MatchId",
                        column: x => x.MatchId,
                        principalTable: "MatchAuthorityBindings",
                        principalColumn: "MatchId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GameClientSessions_FirstSeenAtUtc",
                table: "GameClientSessions",
                column: "FirstSeenAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_MatchClientTimings_MatchId_UserId_ReconnectEvidenceEventId",
                table: "MatchClientTimings",
                columns: new[] { "MatchId", "UserId", "ReconnectEvidenceEventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MatchClientTimings_RecordedAtUtc_Kind",
                table: "MatchClientTimings",
                columns: new[] { "RecordedAtUtc", "Kind" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GameClientSessions");

            migrationBuilder.DropTable(
                name: "MatchClientTimings");
        }
    }
}
