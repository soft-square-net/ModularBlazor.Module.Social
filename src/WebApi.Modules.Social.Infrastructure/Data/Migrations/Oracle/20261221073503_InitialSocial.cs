using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.Oracle
{
    /// <inheritdoc />
    public partial class InitialSocial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "social_accounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Network = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    ExternalId = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    DisplayName = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    SecretRef = table.Column<string>(type: "NCLOB", maxLength: 4000, nullable: true),
                    PosterIds = table.Column<string>(type: "NCLOB", maxLength: 4000, nullable: false),
                    ConnectedBy = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    ConnectedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    DisconnectedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true),
                    LastError = table.Column<string>(type: "NVARCHAR2(500)", maxLength: 500, nullable: true),
                    Version = table.Column<int>(type: "NUMBER(10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_accounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "social_audit",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    UserId = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    ActorId = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: true),
                    Action = table.Column<string>(type: "NVARCHAR2(40)", maxLength: 40, nullable: false),
                    AccountId = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    PostId = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    Detail = table.Column<string>(type: "NVARCHAR2(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_audit", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "social_oauth_states",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Network = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    UserId = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    VerifierRef = table.Column<string>(type: "NCLOB", maxLength: 4000, nullable: false),
                    UserTokenRef = table.Column<string>(type: "NCLOB", maxLength: 4000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    ConsumedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_oauth_states", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "social_posts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    StoryId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<string>(type: "NVARCHAR2(40)", maxLength: 40, nullable: false),
                    Culture = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    Network = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    AccountId = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    State = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    Text = table.Column<string>(type: "NCLOB", maxLength: 4000, nullable: false),
                    LinkUrl = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: false),
                    ImageUrl = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: true),
                    IdempotencyKey = table.Column<string>(type: "NVARCHAR2(300)", maxLength: 300, nullable: false),
                    ExternalId = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    ExternalUrl = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: true),
                    Error = table.Column<string>(type: "NVARCHAR2(500)", maxLength: 500, nullable: true),
                    Attempts = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    CreatedBy = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    ActedBy = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    PostedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true),
                    DeletedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true),
                    Version = table.Column<int>(type: "NUMBER(10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_posts", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_social_accounts_TenantId",
                table: "social_accounts",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_accounts_TenantId_Network_ExternalId",
                table: "social_accounts",
                columns: new[] { "TenantId", "Network", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_social_audit_TenantId",
                table: "social_audit",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_audit_TenantId_At",
                table: "social_audit",
                columns: new[] { "TenantId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_social_oauth_states_State",
                table: "social_oauth_states",
                column: "State",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_social_oauth_states_TenantId",
                table: "social_oauth_states",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_posts_TenantId",
                table: "social_posts",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_posts_TenantId_CreatedAt",
                table: "social_posts",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_social_posts_TenantId_IdempotencyKey",
                table: "social_posts",
                columns: new[] { "TenantId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_social_posts_TenantId_StoryId",
                table: "social_posts",
                columns: new[] { "TenantId", "StoryId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "social_accounts");

            migrationBuilder.DropTable(
                name: "social_audit");

            migrationBuilder.DropTable(
                name: "social_oauth_states");

            migrationBuilder.DropTable(
                name: "social_posts");
        }
    }
}
