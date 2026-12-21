using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.Oracle
{
    /// <inheritdoc />
    public partial class LinkedInTikTokOwnApps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "VideoId",
                table: "social_post_videos",
                type: "NVARCHAR2(80)",
                maxLength: 80,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "NVARCHAR2(20)",
                oldMaxLength: 20,
                oldNullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "OwnApp",
                table: "social_oauth_states",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "OwnApp",
                table: "social_accounts",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "social_tenant_apps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Network = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    ClientId = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    SecretRef = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    SetBy = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    SetAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    Version = table.Column<int>(type: "NUMBER(10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_tenant_apps", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_social_tenant_apps_TenantId",
                table: "social_tenant_apps",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_tenant_apps_TenantId_Network",
                table: "social_tenant_apps",
                columns: new[] { "TenantId", "Network" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "social_tenant_apps");

            migrationBuilder.DropColumn(
                name: "OwnApp",
                table: "social_oauth_states");

            migrationBuilder.DropColumn(
                name: "OwnApp",
                table: "social_accounts");

            migrationBuilder.AlterColumn<string>(
                name: "VideoId",
                table: "social_post_videos",
                type: "NVARCHAR2(20)",
                maxLength: 20,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "NVARCHAR2(80)",
                oldMaxLength: 80,
                oldNullable: true);
        }
    }
}
