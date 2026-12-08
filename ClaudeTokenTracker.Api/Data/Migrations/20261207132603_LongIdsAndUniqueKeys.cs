using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClaudeTokenTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class LongIdsAndUniqueKeys : Migration
    {
        private const string UsageColumns = """
            [MessageKey], [SessionId], [Project], [Cwd], [Timestamp], [Model], [InputTokens], [OutputTokens],
            [CacheCreationTokens], [CacheReadTokens], [IsSidechain], [SourceFolder], [IngestedUtc]
            """;

        private const string UsageColumnTypes = """
            [MessageKey] nvarchar(200) NOT NULL,
            [SessionId] nvarchar(100) NOT NULL,
            [Project] nvarchar(400) NOT NULL,
            [Cwd] nvarchar(1000) NULL,
            [Timestamp] datetime2 NOT NULL,
            [Model] nvarchar(100) NULL,
            [InputTokens] bigint NOT NULL,
            [OutputTokens] bigint NOT NULL,
            [CacheCreationTokens] bigint NOT NULL,
            [CacheReadTokens] bigint NOT NULL,
            [IsSidechain] bit NOT NULL,
            [SourceFolder] nvarchar(800) NULL,
            [IngestedUtc] datetime2 NOT NULL
            """;

        private const string UsageSecondaryIndexes = """
            CREATE INDEX [IX_UsageMessages_Project] ON [UsageMessages] ([Project]);
            CREATE INDEX [IX_UsageMessages_SessionId] ON [UsageMessages] ([SessionId]);
            CREATE INDEX [IX_UsageMessages_SourceFolder] ON [UsageMessages] ([SourceFolder]);
            CREATE INDEX [IX_UsageMessages_Timestamp] ON [UsageMessages] ([Timestamp]);
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                CREATE TABLE [UsageMessages_New] (
                    [Id] bigint NOT NULL IDENTITY,
                    {UsageColumnTypes},
                    CONSTRAINT [PK_UsageMessages_New] PRIMARY KEY ([Id]));
                INSERT INTO [UsageMessages_New] ({UsageColumns}) SELECT {UsageColumns} FROM [UsageMessages];
                DROP TABLE [UsageMessages];
                EXEC sp_rename N'UsageMessages_New', N'UsageMessages';
                EXEC sp_rename N'PK_UsageMessages_New', N'PK_UsageMessages', N'OBJECT';
                CREATE UNIQUE INDEX [IX_UsageMessages_MessageKey] ON [UsageMessages] ([MessageKey]);
                {UsageSecondaryIndexes}
                """);

            migrationBuilder.Sql("""
                CREATE TABLE [TrackedFiles_New] (
                    [Id] bigint NOT NULL IDENTITY,
                    [PathHash] nvarchar(64) NOT NULL,
                    [Path] nvarchar(max) NOT NULL,
                    [Offset] bigint NOT NULL,
                    [LastSeenUtc] datetime2 NOT NULL,
                    CONSTRAINT [PK_TrackedFiles_New] PRIMARY KEY ([Id]));
                INSERT INTO [TrackedFiles_New] ([PathHash], [Path], [Offset], [LastSeenUtc])
                    SELECT [PathHash], [Path], [Offset], [LastSeenUtc] FROM [TrackedFiles];
                DROP TABLE [TrackedFiles];
                EXEC sp_rename N'TrackedFiles_New', N'TrackedFiles';
                EXEC sp_rename N'PK_TrackedFiles_New', N'PK_TrackedFiles', N'OBJECT';
                CREATE UNIQUE INDEX [IX_TrackedFiles_PathHash] ON [TrackedFiles] ([PathHash]);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                CREATE TABLE [UsageMessages_Old] (
                    {UsageColumnTypes},
                    CONSTRAINT [PK_UsageMessages_Old] PRIMARY KEY ([MessageKey]));
                INSERT INTO [UsageMessages_Old] ({UsageColumns})
                    SELECT {UsageColumns} FROM [UsageMessages] WITH (INDEX([IX_UsageMessages_MessageKey])) ORDER BY [MessageKey];
                DROP TABLE [UsageMessages];
                EXEC sp_rename N'UsageMessages_Old', N'UsageMessages';
                EXEC sp_rename N'PK_UsageMessages_Old', N'PK_UsageMessages', N'OBJECT';
                {UsageSecondaryIndexes}
                """);

            migrationBuilder.Sql("""
                CREATE TABLE [TrackedFiles_Old] (
                    [PathHash] nvarchar(64) NOT NULL,
                    [Path] nvarchar(max) NOT NULL,
                    [Offset] bigint NOT NULL,
                    [LastSeenUtc] datetime2 NOT NULL,
                    CONSTRAINT [PK_TrackedFiles_Old] PRIMARY KEY ([PathHash]));
                INSERT INTO [TrackedFiles_Old] ([PathHash], [Path], [Offset], [LastSeenUtc])
                    SELECT [PathHash], [Path], [Offset], [LastSeenUtc] FROM [TrackedFiles] WITH (INDEX([IX_TrackedFiles_PathHash])) ORDER BY [PathHash];
                DROP TABLE [TrackedFiles];
                EXEC sp_rename N'TrackedFiles_Old', N'TrackedFiles';
                EXEC sp_rename N'PK_TrackedFiles_Old', N'PK_TrackedFiles', N'OBJECT';
                """);
        }
    }
}
