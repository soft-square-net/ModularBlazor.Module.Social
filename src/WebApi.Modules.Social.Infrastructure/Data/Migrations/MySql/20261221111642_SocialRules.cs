using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class SocialRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DueAt",
                table: "social_posts",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LastEventVersion",
                table: "social_posts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LeaseOwner",
                table: "social_posts",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LeaseUntil",
                table: "social_posts",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RuleId",
                table: "social_posts",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "social_posts",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "StoryChangedAt",
                table: "social_posts",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UnpublishedAt",
                table: "social_posts",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "social_rules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    Enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    AccountId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Cultures = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    SectionPaths = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    CategoryIds = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    TextTemplate = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    CreatedBy = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_rules", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_social_posts_TenantId_State_DueAt",
                table: "social_posts",
                columns: new[] { "TenantId", "State", "DueAt" });

            migrationBuilder.CreateIndex(
                name: "IX_social_rules_TenantId",
                table: "social_rules",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_rules_TenantId_Name",
                table: "social_rules",
                columns: new[] { "TenantId", "Name" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "social_rules");

            migrationBuilder.DropIndex(
                name: "IX_social_posts_TenantId_State_DueAt",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "DueAt",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "LastEventVersion",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "LeaseOwner",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "LeaseUntil",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "RuleId",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "StoryChangedAt",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "UnpublishedAt",
                table: "social_posts");
        }
    }
}
