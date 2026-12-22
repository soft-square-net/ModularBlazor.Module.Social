using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class DataDeletionAndLegalSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PlatformUserId",
                schema: "social",
                table: "accounts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "deletion_requests",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Network = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    UserHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PlatformUserId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AccountsRemoved = table.Column<int>(type: "integer", nullable: false),
                    CommentsDeleted = table.Column<int>(type: "integer", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deletion_requests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "legal_snapshots",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LegalNameAr = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    LegalNameEn = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    PrimaryDomain = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    Missing = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    RefreshedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_legal_snapshots", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_accounts_TenantId_Network_PlatformUserId",
                schema: "social",
                table: "accounts",
                columns: new[] { "TenantId", "Network", "PlatformUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_deletion_requests_TenantId",
                schema: "social",
                table: "deletion_requests",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_deletion_requests_TenantId_Code",
                schema: "social",
                table: "deletion_requests",
                columns: new[] { "TenantId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_deletion_requests_TenantId_Network_UserHash",
                schema: "social",
                table: "deletion_requests",
                columns: new[] { "TenantId", "Network", "UserHash" });

            migrationBuilder.CreateIndex(
                name: "IX_legal_snapshots_TenantId",
                schema: "social",
                table: "legal_snapshots",
                column: "TenantId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "deletion_requests",
                schema: "social");

            migrationBuilder.DropTable(
                name: "legal_snapshots",
                schema: "social");

            migrationBuilder.DropIndex(
                name: "IX_accounts_TenantId_Network_PlatformUserId",
                schema: "social",
                table: "accounts");

            migrationBuilder.DropColumn(
                name: "PlatformUserId",
                schema: "social",
                table: "accounts");
        }
    }
}
