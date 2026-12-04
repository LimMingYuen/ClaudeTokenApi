using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClaudeTokenTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TrackedFiles",
                columns: table => new
                {
                    PathHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Path = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Offset = table.Column<long>(type: "bigint", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrackedFiles", x => x.PathHash);
                });

            migrationBuilder.CreateTable(
                name: "UsageMessages",
                columns: table => new
                {
                    MessageKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SessionId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Project = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    Cwd = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Timestamp = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    InputTokens = table.Column<long>(type: "bigint", nullable: false),
                    OutputTokens = table.Column<long>(type: "bigint", nullable: false),
                    CacheCreationTokens = table.Column<long>(type: "bigint", nullable: false),
                    CacheReadTokens = table.Column<long>(type: "bigint", nullable: false),
                    IsSidechain = table.Column<bool>(type: "bit", nullable: false),
                    SourceFolder = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: true),
                    IngestedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UsageMessages", x => x.MessageKey);
                });

            migrationBuilder.CreateTable(
                name: "WatchFolders",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Path = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    AddedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastScanUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WatchFolders", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UsageMessages_Project",
                table: "UsageMessages",
                column: "Project");

            migrationBuilder.CreateIndex(
                name: "IX_UsageMessages_SessionId",
                table: "UsageMessages",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_UsageMessages_SourceFolder",
                table: "UsageMessages",
                column: "SourceFolder");

            migrationBuilder.CreateIndex(
                name: "IX_UsageMessages_Timestamp",
                table: "UsageMessages",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_WatchFolders_Path",
                table: "WatchFolders",
                column: "Path",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TrackedFiles");

            migrationBuilder.DropTable(
                name: "UsageMessages");

            migrationBuilder.DropTable(
                name: "WatchFolders");
        }
    }
}
