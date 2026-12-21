using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.Oracle
{
    /// <inheritdoc />
    public partial class ApprovalAndIntegrationEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AuthorMayApprove",
                table: "social_rules",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresApproval",
                table: "social_rules",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalOccurrence",
                table: "social_posts",
                type: "NVARCHAR2(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalRunId",
                table: "social_posts",
                type: "NVARCHAR2(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovedAt",
                table: "social_posts",
                type: "TIMESTAMP(7) WITH TIME ZONE",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovedBy",
                table: "social_posts",
                type: "NVARCHAR2(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AuthorMayApprove",
                table: "social_posts",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DecidedAt",
                table: "social_posts",
                type: "TIMESTAMP(7) WITH TIME ZONE",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectedBy",
                table: "social_posts",
                type: "NVARCHAR2(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectionReason",
                table: "social_posts",
                type: "NVARCHAR2(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresApproval",
                table: "social_posts",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SubmittedBy",
                table: "social_posts",
                type: "NVARCHAR2(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "UnitId",
                table: "social_posts",
                type: "RAW(16)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "social_applied_commands",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    CommandId = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    RequestHash = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    ResponseJson = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_applied_commands", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "social_integration_inbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    Type = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    Source = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_integration_inbox", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "social_integration_outbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    Type = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Envelope = table.Column<string>(type: "NVARCHAR2(2000)", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true),
                    Attempts = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    LastError = table.Column<string>(type: "NVARCHAR2(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_integration_outbox", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_social_applied_commands_TenantId",
                table: "social_applied_commands",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_applied_commands_TenantId_CommandId",
                table: "social_applied_commands",
                columns: new[] { "TenantId", "CommandId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_social_integration_inbox_ProcessedAt",
                table: "social_integration_inbox",
                column: "ProcessedAt");

            migrationBuilder.CreateIndex(
                name: "IX_social_integration_outbox_SentAt_OccurredAt",
                table: "social_integration_outbox",
                columns: new[] { "SentAt", "OccurredAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "social_applied_commands");

            migrationBuilder.DropTable(
                name: "social_integration_inbox");

            migrationBuilder.DropTable(
                name: "social_integration_outbox");

            migrationBuilder.DropColumn(
                name: "AuthorMayApprove",
                table: "social_rules");

            migrationBuilder.DropColumn(
                name: "RequiresApproval",
                table: "social_rules");

            migrationBuilder.DropColumn(
                name: "ApprovalOccurrence",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "ApprovalRunId",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "ApprovedAt",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "ApprovedBy",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "AuthorMayApprove",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "DecidedAt",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "RejectedBy",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "RejectionReason",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "RequiresApproval",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "SubmittedBy",
                table: "social_posts");

            migrationBuilder.DropColumn(
                name: "UnitId",
                table: "social_posts");
        }
    }
}
