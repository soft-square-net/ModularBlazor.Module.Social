using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class SocialRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DueAt",
                schema: "social",
                table: "posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LastEventVersion",
                schema: "social",
                table: "posts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LeaseOwner",
                schema: "social",
                table: "posts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LeaseUntil",
                schema: "social",
                table: "posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RuleId",
                schema: "social",
                table: "posts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Source",
                schema: "social",
                table: "posts",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StoryChangedAt",
                schema: "social",
                table: "posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UnpublishedAt",
                schema: "social",
                table: "posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "rules",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Cultures = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    SectionPaths = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CategoryIds = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    TextTemplate = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rules", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_posts_TenantId_State_DueAt",
                schema: "social",
                table: "posts",
                columns: new[] { "TenantId", "State", "DueAt" });

            migrationBuilder.CreateIndex(
                name: "IX_rules_TenantId",
                schema: "social",
                table: "rules",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_rules_TenantId_Name",
                schema: "social",
                table: "rules",
                columns: new[] { "TenantId", "Name" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "rules",
                schema: "social");

            migrationBuilder.DropIndex(
                name: "IX_posts_TenantId_State_DueAt",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "DueAt",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "LastEventVersion",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "LeaseOwner",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "LeaseUntil",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "RuleId",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "Source",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "StoryChangedAt",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "UnpublishedAt",
                schema: "social",
                table: "posts");
        }
    }
}
