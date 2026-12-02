using Microsoft.EntityFrameworkCore;

namespace PRISM.Web.Data;

public static class PrismDatabaseMigrator
{
    public static async Task EnsureInitializedAndMigratedAsync(
        PrismDbContext db,
        CancellationToken cancellationToken = default)
    {
        await db.Database.EnsureCreatedAsync(cancellationToken);

        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await ExecuteNonQueryAsync(connection, "PRAGMA foreign_keys = ON;", cancellationToken);

        if (!string.Equals(connection.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase))
        {
            await ExecuteNonQueryAsync(connection, "PRAGMA journal_mode = WAL;", cancellationToken);
        }

        // Backward-compatible table creation for existing databases
        await ExecuteNonQueryAsync(
            connection,
            """
            CREATE TABLE IF NOT EXISTS "SearchHistories" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_SearchHistories" PRIMARY KEY AUTOINCREMENT,
                "Query" TEXT NOT NULL,
                "ResultCount" INTEGER NOT NULL,
                "SearchedAt" TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_SearchHistories_SearchedAt" ON "SearchHistories" ("SearchedAt");
            """,
            cancellationToken);

        if (!await ColumnExistsAsync(connection, "QuerySources", "DocumentNameSnapshot", cancellationToken))
        {
            await MigrateQuerySourcesToSnapshotSchemaAsync(connection, cancellationToken);
        }
    }

    private static async Task<bool> ColumnExistsAsync(
        System.Data.Common.DbConnection connection,
        string tableName,
        string columnName,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var name = reader.GetString(1);
            if (string.Equals(name, columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static async Task MigrateQuerySourcesToSnapshotSchemaAsync(
        System.Data.Common.DbConnection connection,
        CancellationToken cancellationToken)
    {
        // Temporarily disable FK checks during table rebuild inside transaction
        await ExecuteNonQueryAsync(connection, "PRAGMA foreign_keys = OFF;", cancellationToken);

        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                CREATE TABLE "QuerySources_migrated" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_QuerySources" PRIMARY KEY AUTOINCREMENT,
                    "QueryHistoryId" INTEGER NOT NULL,
                    "DocumentChunkId" INTEGER NULL,
                    "RelevanceScore" REAL NOT NULL,
                    "Rank" INTEGER NOT NULL,
                    "DocumentIdSnapshot" INTEGER NOT NULL,
                    "DocumentNameSnapshot" TEXT NOT NULL,
                    "ChunkIndexSnapshot" INTEGER NOT NULL,
                    "PageNumberSnapshot" INTEGER NULL,
                    "ExcerptSnapshot" TEXT NOT NULL,
                    CONSTRAINT "FK_QuerySources_QueryHistories_QueryHistoryId" FOREIGN KEY ("QueryHistoryId") REFERENCES "QueryHistories" ("Id") ON DELETE CASCADE,
                    CONSTRAINT "FK_QuerySources_DocumentChunks_DocumentChunkId" FOREIGN KEY ("DocumentChunkId") REFERENCES "DocumentChunks" ("Id") ON DELETE SET NULL
                );

                INSERT INTO "QuerySources_migrated" (
                    "Id",
                    "QueryHistoryId",
                    "DocumentChunkId",
                    "RelevanceScore",
                    "Rank",
                    "DocumentIdSnapshot",
                    "DocumentNameSnapshot",
                    "ChunkIndexSnapshot",
                    "PageNumberSnapshot",
                    "ExcerptSnapshot"
                )
                SELECT
                    qs."Id",
                    qs."QueryHistoryId",
                    qs."DocumentChunkId",
                    qs."RelevanceScore",
                    qs."Rank",
                    COALESCE(d."Id", 0),
                    COALESCE(d."OriginalFileName", 'Unknown Document'),
                    COALESCE(dc."ChunkIndex", 0),
                    dc."PageNumber",
                    CASE
                        WHEN dc."Content" IS NULL THEN ''
                        WHEN length(dc."Content") <= 420 THEN dc."Content"
                        ELSE substr(dc."Content", 1, 420) || '...'
                    END
                FROM "QuerySources" qs
                LEFT JOIN "DocumentChunks" dc ON dc."Id" = qs."DocumentChunkId"
                LEFT JOIN "Documents" d ON d."Id" = dc."DocumentId";

                DROP TABLE "QuerySources";
                ALTER TABLE "QuerySources_migrated" RENAME TO "QuerySources";
                CREATE INDEX IF NOT EXISTS "IX_QuerySources_DocumentChunkId" ON "QuerySources" ("DocumentChunkId");
                CREATE INDEX IF NOT EXISTS "IX_QuerySources_QueryHistoryId_Rank" ON "QuerySources" ("QueryHistoryId", "Rank");
                """;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }
        finally
        {
            await ExecuteNonQueryAsync(connection, "PRAGMA foreign_keys = ON;", cancellationToken);
        }
    }

    private static async Task ExecuteNonQueryAsync(
        System.Data.Common.DbConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
