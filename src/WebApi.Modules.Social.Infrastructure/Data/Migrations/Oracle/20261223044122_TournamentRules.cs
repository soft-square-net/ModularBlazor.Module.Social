using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.Oracle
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
                type: "NVARCHAR2(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "story");

            migrationBuilder.AddColumn<int>(
                name: "TournamentId",
                table: "social_rules",
                type: "NUMBER(10)",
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
