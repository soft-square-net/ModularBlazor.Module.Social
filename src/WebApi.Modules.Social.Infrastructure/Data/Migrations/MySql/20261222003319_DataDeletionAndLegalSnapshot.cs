using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class DataDeletionAndLegalSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PlatformUserId",
                table: "social_accounts",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "social_deletion_requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Code = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    Network = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    UserHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    PlatformUserId = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    AccountsRemoved = table.Column<int>(type: "int", nullable: false),
                    CommentsDeleted = table.Column<int>(type: "int", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    LastError = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_deletion_requests", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "social_legal_snapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    LegalNameAr = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    LegalNameEn = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    PrimaryDomain = table.Column<string>(type: "varchar(253)", maxLength: 253, nullable: true),
                    Missing = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    RefreshedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_legal_snapshots", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_social_accounts_TenantId_Network_PlatformUserId",
                table: "social_accounts",
                columns: new[] { "TenantId", "Network", "PlatformUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_social_deletion_requests_TenantId",
                table: "social_deletion_requests",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_deletion_requests_TenantId_Code",
                table: "social_deletion_requests",
                columns: new[] { "TenantId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_social_deletion_requests_TenantId_Network_UserHash",
                table: "social_deletion_requests",
                columns: new[] { "TenantId", "Network", "UserHash" });

            migrationBuilder.CreateIndex(
                name: "IX_social_legal_snapshots_TenantId",
                table: "social_legal_snapshots",
                column: "TenantId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "social_deletion_requests");

            migrationBuilder.DropTable(
                name: "social_legal_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_social_accounts_TenantId_Network_PlatformUserId",
                table: "social_accounts");

            migrationBuilder.DropColumn(
                name: "PlatformUserId",
                table: "social_accounts");
        }
    }
}
