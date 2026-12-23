using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class TournamentRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Source",
                schema: "social",
                table: "rules",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "story");

            migrationBuilder.AddColumn<int>(
                name: "TournamentId",
                schema: "social",
                table: "rules",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Source",
                schema: "social",
                table: "rules");

            migrationBuilder.DropColumn(
                name: "TournamentId",
                schema: "social",
                table: "rules");
        }
    }
}
