using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class ApprovalAndIntegrationEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AuthorMayApprove",
                schema: "social",
                table: "rules",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresApproval",
                schema: "social",
                table: "rules",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalOccurrence",
                schema: "social",
                table: "posts",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalRunId",
                schema: "social",
                table: "posts",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovedAt",
                schema: "social",
                table: "posts",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovedBy",
                schema: "social",
                table: "posts",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AuthorMayApprove",
                schema: "social",
                table: "posts",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DecidedAt",
                schema: "social",
                table: "posts",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectedBy",
                schema: "social",
                table: "posts",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectionReason",
                schema: "social",
                table: "posts",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresApproval",
                schema: "social",
                table: "posts",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SubmittedBy",
                schema: "social",
                table: "posts",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "UnitId",
                schema: "social",
                table: "posts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "applied_commands",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CommandId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    RequestHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ResponseJson = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_applied_commands", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "integration_inbox",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Source = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_integration_inbox", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "integration_outbox",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TenantId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Envelope = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_integration_outbox", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_applied_commands_TenantId",
                schema: "social",
                table: "applied_commands",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_applied_commands_TenantId_CommandId",
                schema: "social",
                table: "applied_commands",
                columns: new[] { "TenantId", "CommandId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_integration_inbox_ProcessedAt",
                schema: "social",
                table: "integration_inbox",
                column: "ProcessedAt");

            migrationBuilder.CreateIndex(
                name: "IX_integration_outbox_SentAt_OccurredAt",
                schema: "social",
                table: "integration_outbox",
                columns: new[] { "SentAt", "OccurredAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "applied_commands",
                schema: "social");

            migrationBuilder.DropTable(
                name: "integration_inbox",
                schema: "social");

            migrationBuilder.DropTable(
                name: "integration_outbox",
                schema: "social");

            migrationBuilder.DropColumn(
                name: "AuthorMayApprove",
                schema: "social",
                table: "rules");

            migrationBuilder.DropColumn(
                name: "RequiresApproval",
                schema: "social",
                table: "rules");

            migrationBuilder.DropColumn(
                name: "ApprovalOccurrence",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "ApprovalRunId",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "ApprovedAt",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "ApprovedBy",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "AuthorMayApprove",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "DecidedAt",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "RejectedBy",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "RejectionReason",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "RequiresApproval",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "SubmittedBy",
                schema: "social",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "UnitId",
                schema: "social",
                table: "posts");
        }
    }
}
