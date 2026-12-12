using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EchoProtocol.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddPingSamplesAndReplayIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int[]>(
                name: "PingValues",
                table: "GameClientQualityWindows",
                type: "integer[]",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_MatchPlayerBindings_UserId_MatchId",
                table: "MatchPlayerBindings",
                columns: new[] { "UserId", "MatchId" },
                filter: "\"Participated\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MatchPlayerBindings_UserId_MatchId",
                table: "MatchPlayerBindings");

            migrationBuilder.DropColumn(
                name: "PingValues",
                table: "GameClientQualityWindows");
        }
    }
}
