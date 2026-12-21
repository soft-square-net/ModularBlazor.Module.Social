using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class LinkedInTikTokOwnApps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "VideoId",
                schema: "social",
                table: "post_videos",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20,
                oldNullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "OwnApp",
                schema: "social",
                table: "oauth_states",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "OwnApp",
                schema: "social",
                table: "accounts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "tenant_apps",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Network = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ClientId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SecretRef = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SetBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SetAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_apps", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_tenant_apps_TenantId",
                schema: "social",
                table: "tenant_apps",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_tenant_apps_TenantId_Network",
                schema: "social",
                table: "tenant_apps",
                columns: new[] { "TenantId", "Network" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tenant_apps",
                schema: "social");

            migrationBuilder.DropColumn(
                name: "OwnApp",
                schema: "social",
                table: "oauth_states");

            migrationBuilder.DropColumn(
                name: "OwnApp",
                schema: "social",
                table: "accounts");

            migrationBuilder.AlterColumn<string>(
                name: "VideoId",
                schema: "social",
                table: "post_videos",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(80)",
                oldMaxLength: 80,
                oldNullable: true);
        }
    }
}
