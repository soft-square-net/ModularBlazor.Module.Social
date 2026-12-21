using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.Oracle
{
    /// <inheritdoc />
    public partial class AccountLeases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LeaseOwner",
                table: "social_accounts",
                type: "NVARCHAR2(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "LeaseUntilTicks",
                table: "social_accounts",
                type: "NUMBER(19)",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LeaseOwner",
                table: "social_accounts");

            migrationBuilder.DropColumn(
                name: "LeaseUntilTicks",
                table: "social_accounts");
        }
    }
}
