using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class YouTubeVideos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "social_post_videos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    SourceRef = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: false),
                    Title = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    TagList = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    Privacy = table.Column<int>(type: "int", nullable: false),
                    MadeForKids = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CategoryId = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false),
                    Language = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true),
                    UploadSessionRef = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: true),
                    BytesUploaded = table.Column<long>(type: "bigint", nullable: false),
                    TotalBytes = table.Column<long>(type: "bigint", nullable: false),
                    VideoId = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true),
                    ActualPrivacy = table.Column<int>(type: "int", nullable: true),
                    UploadedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_post_videos", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_social_post_videos_TenantId",
                table: "social_post_videos",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_social_post_videos_TenantId_VideoId",
                table: "social_post_videos",
                columns: new[] { "TenantId", "VideoId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "social_post_videos");
        }
    }
}
