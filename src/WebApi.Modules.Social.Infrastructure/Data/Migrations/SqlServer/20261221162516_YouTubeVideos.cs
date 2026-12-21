using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class YouTubeVideos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "post_videos",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SourceRef = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    TagList = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Privacy = table.Column<int>(type: "int", nullable: false),
                    MadeForKids = table.Column<bool>(type: "bit", nullable: false),
                    CategoryId = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Language = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    UploadSessionRef = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    BytesUploaded = table.Column<long>(type: "bigint", nullable: false),
                    TotalBytes = table.Column<long>(type: "bigint", nullable: false),
                    VideoId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    ActualPrivacy = table.Column<int>(type: "int", nullable: true),
                    UploadedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_post_videos", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_post_videos_TenantId",
                schema: "social",
                table: "post_videos",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_post_videos_TenantId_VideoId",
                schema: "social",
                table: "post_videos",
                columns: new[] { "TenantId", "VideoId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "post_videos",
                schema: "social");
        }
    }
}
