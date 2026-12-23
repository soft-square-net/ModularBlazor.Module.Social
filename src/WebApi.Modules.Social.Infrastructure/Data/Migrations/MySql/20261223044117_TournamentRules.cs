using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class TournamentRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "social_rules",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "story");

            migrationBuilder.AddColumn<int>(
                name: "TournamentId",
                table: "social_rules",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Source",
                table: "social_rules");

            migrationBuilder.DropColumn(
                name: "TournamentId",
                table: "social_rules");
        }
    }
}
