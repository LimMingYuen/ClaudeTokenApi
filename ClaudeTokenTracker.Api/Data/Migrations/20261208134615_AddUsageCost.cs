using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ClaudeTokenTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUsageCost : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "CacheWrite1hTokens",
                table: "UsageMessages",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<decimal>(
                name: "CostUsd",
                table: "UsageMessages",
                type: "decimal(19,9)",
                precision: 19,
                scale: 9,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsFast",
                table: "UsageMessages",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "WebSearchRequests",
                table: "UsageMessages",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<decimal>(
                name: "CostUsd",
                table: "UsageHours",
                type: "decimal(19,9)",
                precision: 19,
                scale: 9,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ModelPrices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsFast = table.Column<bool>(type: "bit", nullable: false),
                    InputPerMTok = table.Column<decimal>(type: "decimal(19,9)", precision: 19, scale: 9, nullable: false),
                    OutputPerMTok = table.Column<decimal>(type: "decimal(19,9)", precision: 19, scale: 9, nullable: false),
                    CacheWrite5mPerMTok = table.Column<decimal>(type: "decimal(19,9)", precision: 19, scale: 9, nullable: false),
                    CacheWrite1hPerMTok = table.Column<decimal>(type: "decimal(19,9)", precision: 19, scale: 9, nullable: false),
                    CacheReadPerMTok = table.Column<decimal>(type: "decimal(19,9)", precision: 19, scale: 9, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModelPrices", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "ModelPrices",
                columns: new[] { "Id", "CacheReadPerMTok", "CacheWrite1hPerMTok", "CacheWrite5mPerMTok", "InputPerMTok", "IsFast", "Model", "OutputPerMTok" },
                values: new object[,]
                {
                    { 1, 0.20m, 16m, 10.00m, 8m, false, "claude-fable-5-2", 40m },
                    { 2, 0.20m, 16m, 10.00m, 8m, false, "claude-mythos-5-2", 40m },
                    { 3, 0.25m, 20m, 12.50m, 10m, false, "claude-fable-5-1", 50m },
                    { 4, 0.25m, 20m, 12.50m, 10m, false, "claude-mythos-5-1", 50m },
                    { 5, 1.00m, 20m, 12.50m, 10m, false, "claude-fable-5", 50m },
                    { 6, 0.20m, 8m, 5.00m, 4m, false, "claude-opus-5-5", 20m },
                    { 7, 0.50m, 10m, 6.25m, 5m, false, "claude-opus-5", 25m },
                    { 8, 0.50m, 10m, 6.25m, 5m, false, "claude-opus-4-8", 25m },
                    { 9, 0.50m, 10m, 6.25m, 5m, false, "claude-opus-4-7", 25m },
                    { 10, 0.50m, 10m, 6.25m, 5m, false, "claude-opus-4-6", 25m },
                    { 11, 0.10m, 4m, 2.50m, 2m, false, "claude-sonnet-5-5", 10m },
                    { 12, 0.20m, 4m, 2.50m, 2m, false, "claude-sonnet-5", 10m },
                    { 13, 0.30m, 6m, 3.75m, 3m, false, "claude-sonnet-4-6", 15m },
                    { 14, 0.01m, 0.20m, 0.1250m, 0.10m, false, "claude-haiku-5-5", 0.50m },
                    { 15, 0.10m, 2m, 1.25m, 1m, false, "claude-haiku-4-5", 5m },
                    { 16, 0.40m, 16m, 10.00m, 8m, true, "claude-opus-5-5", 40m },
                    { 17, 0.40m, 32m, 20.00m, 16m, true, "claude-fable-5-2", 80m },
                    { 18, 0.40m, 32m, 20.00m, 16m, true, "claude-mythos-5-2", 80m },
                    { 19, 1.00m, 20m, 12.50m, 10m, true, "claude-opus-5", 50m }
                });

            migrationBuilder.CreateIndex(
                name: "IX_ModelPrices_Model_IsFast",
                table: "ModelPrices",
                columns: new[] { "Model", "IsFast" },
                unique: true);

            migrationBuilder.Sql("UPDATE UsageMessages SET CacheWrite1hTokens = CacheCreationTokens");
            foreach (var table in new[] { "UsageMessages", "UsageHours" })
            {
                migrationBuilder.Sql($"""
                    UPDATE u SET CostUsd = CAST((u.InputTokens * p.InputPerMTok + u.OutputTokens * p.OutputPerMTok
                        + u.CacheCreationTokens * p.CacheWrite1hPerMTok + u.CacheReadTokens * p.CacheReadPerMTok) / 1000000.0 AS decimal(19, 9))
                    FROM {table} u
                    JOIN ModelPrices p ON p.IsFast = 0
                        AND (u.Model = p.Model OR u.Model LIKE p.Model + '-[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]')
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ModelPrices");

            migrationBuilder.DropColumn(
                name: "CacheWrite1hTokens",
                table: "UsageMessages");

            migrationBuilder.DropColumn(
                name: "CostUsd",
                table: "UsageMessages");

            migrationBuilder.DropColumn(
                name: "IsFast",
                table: "UsageMessages");

            migrationBuilder.DropColumn(
                name: "WebSearchRequests",
                table: "UsageMessages");

            migrationBuilder.DropColumn(
                name: "CostUsd",
                table: "UsageHours");
        }
    }
}
