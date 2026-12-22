using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.Oracle
{
    /// <inheritdoc />
    public partial class PendingTokenRevocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "social_pending_revocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    AccountId = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    Network = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    SecretRef = table.Column<string>(type: "NVARCHAR2(500)", maxLength: 500, nullable: false),
                    OwnApp = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    Attempts = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    LastError = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    Version = table.Column<int>(type: "NUMBER(10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_pending_revocations", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_social_pending_revocations_TenantId",
                table: "social_pending_revocations",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_pending_revocations_TenantId_NextAttemptAt",
                table: "social_pending_revocations",
                columns: new[] { "TenantId", "NextAttemptAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "social_pending_revocations");
        }
    }
}
