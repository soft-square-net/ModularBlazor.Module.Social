using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.Oracle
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
                    Id = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    SourceRef = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: false),
                    Title = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    TagList = table.Column<string>(type: "NVARCHAR2(1000)", maxLength: 1000, nullable: false),
                    Privacy = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    MadeForKids = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    CategoryId = table.Column<string>(type: "NVARCHAR2(10)", maxLength: 10, nullable: false),
                    Language = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: true),
                    UploadSessionRef = table.Column<string>(type: "NCLOB", maxLength: 4000, nullable: true),
                    BytesUploaded = table.Column<long>(type: "NUMBER(19)", nullable: false),
                    TotalBytes = table.Column<long>(type: "NUMBER(19)", nullable: false),
                    VideoId = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: true),
                    ActualPrivacy = table.Column<int>(type: "NUMBER(10)", nullable: true),
                    UploadedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true),
                    Version = table.Column<int>(type: "NUMBER(10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_post_videos", x => x.Id);
                });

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
