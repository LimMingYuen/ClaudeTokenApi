using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ClaudeTokenTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddClaude56Prices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "ModelPrices",
                columns: new[] { "Id", "CacheReadPerMTok", "CacheWrite1hPerMTok", "CacheWrite5mPerMTok", "InputPerMTok", "IsFast", "Model", "OutputPerMTok" },
                values: new object[,]
                {
                    { 20, 0.20m, 8m, 5.00m, 4m, false, "claude-opus-5-6", 20m },
                    { 21, 0.10m, 4m, 2.50m, 2m, false, "claude-sonnet-5-6", 10m },
                    { 22, 0.40m, 16m, 10.00m, 8m, true, "claude-opus-5-6", 40m }
                });

            migrationBuilder.Sql("""
                UPDATE u SET CostUsd = CAST((u.InputTokens * p.InputPerMTok + u.OutputTokens * p.OutputPerMTok
                    + (u.CacheCreationTokens - u.CacheWrite1hTokens) * p.CacheWrite5mPerMTok
                    + u.CacheWrite1hTokens * p.CacheWrite1hPerMTok + u.CacheReadTokens * p.CacheReadPerMTok) / 1000000.0
                    + u.WebSearchRequests * 0.01 AS decimal(19, 9))
                FROM UsageMessages u
                JOIN ModelPrices p ON p.IsFast = u.IsFast AND p.Id IN (20, 21, 22)
                    AND (u.Model = p.Model OR u.Model LIKE p.Model + '-[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]')
                WHERE u.CostUsd IS NULL
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "ModelPrices",
                keyColumn: "Id",
                keyValue: 20);

            migrationBuilder.DeleteData(
                table: "ModelPrices",
                keyColumn: "Id",
                keyValue: 21);

            migrationBuilder.DeleteData(
                table: "ModelPrices",
                keyColumn: "Id",
                keyValue: 22);
        }
    }
}
