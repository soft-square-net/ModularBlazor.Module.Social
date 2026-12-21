using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.Oracle
{
    /// <inheritdoc />
    public partial class StatsAndComments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "social_api_usage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Network = table.Column<string>(type: "NVARCHAR2(32)", maxLength: 32, nullable: false),
                    Day = table.Column<string>(type: "NVARCHAR2(10)", maxLength: 10, nullable: false),
                    Units = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    Version = table.Column<int>(type: "NUMBER(10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_api_usage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "social_post_comments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    PostId = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    Network = table.Column<string>(type: "NVARCHAR2(32)", maxLength: 32, nullable: false),
                    ExternalId = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    ParentExternalId = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    AuthorName = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    Text = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: false),
                    PostedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_post_comments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "social_post_metrics",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    PostId = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    Network = table.Column<string>(type: "NVARCHAR2(32)", maxLength: 32, nullable: false),
                    Views = table.Column<long>(type: "NUMBER(19)", nullable: true),
                    Likes = table.Column<long>(type: "NUMBER(19)", nullable: true),
                    Shares = table.Column<long>(type: "NUMBER(19)", nullable: true),
                    Comments = table.Column<long>(type: "NUMBER(19)", nullable: true),
                    FetchedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true),
                    NextFetchAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true),
                    LeaseOwner = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true),
                    FailedAttempts = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    LastError = table.Column<string>(type: "NVARCHAR2(500)", maxLength: 500, nullable: true),
                    Unsupported = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    Version = table.Column<int>(type: "NUMBER(10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_post_metrics", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_social_api_usage_TenantId",
                table: "social_api_usage",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_api_usage_TenantId_Network_Day",
                table: "social_api_usage",
                columns: new[] { "TenantId", "Network", "Day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_social_post_comments_TenantId",
                table: "social_post_comments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_post_comments_TenantId_PostedAt",
                table: "social_post_comments",
                columns: new[] { "TenantId", "PostedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_social_post_comments_TenantId_PostId_ExternalId",
                table: "social_post_comments",
                columns: new[] { "TenantId", "PostId", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_social_post_metrics_TenantId",
                table: "social_post_metrics",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_post_metrics_TenantId_NextFetchAt",
                table: "social_post_metrics",
                columns: new[] { "TenantId", "NextFetchAt" });

            migrationBuilder.CreateIndex(
                name: "IX_social_post_metrics_TenantId_PostId",
                table: "social_post_metrics",
                columns: new[] { "TenantId", "PostId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "social_api_usage");

            migrationBuilder.DropTable(
                name: "social_post_comments");

            migrationBuilder.DropTable(
                name: "social_post_metrics");
        }
    }
}
