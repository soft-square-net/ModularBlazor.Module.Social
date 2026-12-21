using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class StatsAndComments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "api_usage",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Network = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Day = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Units = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_api_usage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "post_comments",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    Network = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ParentExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AuthorName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    PostedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_post_comments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "post_metrics",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    Network = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Views = table.Column<long>(type: "bigint", nullable: true),
                    Likes = table.Column<long>(type: "bigint", nullable: true),
                    Shares = table.Column<long>(type: "bigint", nullable: true),
                    Comments = table.Column<long>(type: "bigint", nullable: true),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextFetchAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LeaseOwner = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FailedAttempts = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Unsupported = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_post_metrics", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_api_usage_TenantId",
                schema: "social",
                table: "api_usage",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_api_usage_TenantId_Network_Day",
                schema: "social",
                table: "api_usage",
                columns: new[] { "TenantId", "Network", "Day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_post_comments_TenantId",
                schema: "social",
                table: "post_comments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_post_comments_TenantId_PostedAt",
                schema: "social",
                table: "post_comments",
                columns: new[] { "TenantId", "PostedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_post_comments_TenantId_PostId_ExternalId",
                schema: "social",
                table: "post_comments",
                columns: new[] { "TenantId", "PostId", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_post_metrics_TenantId",
                schema: "social",
                table: "post_metrics",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_post_metrics_TenantId_NextFetchAt",
                schema: "social",
                table: "post_metrics",
                columns: new[] { "TenantId", "NextFetchAt" });

            migrationBuilder.CreateIndex(
                name: "IX_post_metrics_TenantId_PostId",
                schema: "social",
                table: "post_metrics",
                columns: new[] { "TenantId", "PostId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "api_usage",
                schema: "social");

            migrationBuilder.DropTable(
                name: "post_comments",
                schema: "social");

            migrationBuilder.DropTable(
                name: "post_metrics",
                schema: "social");
        }
    }
}
