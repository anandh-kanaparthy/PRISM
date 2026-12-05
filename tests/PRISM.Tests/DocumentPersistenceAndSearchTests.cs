using Microsoft.EntityFrameworkCore;
using PRISM.Tests.TestHelpers;
using PRISM.Web.Models;
using PRISM.Web.Options;
using PRISM.Web.Services.Documents;
using PRISM.Web.Services.Extraction;
using PRISM.Web.Services.Search;

namespace PRISM.Tests;

public class DocumentPersistenceAndSearchTests
{
    private static DocumentService CreateDocumentService(TempPrismEnvironment env)
    {
        var storageOptions = Microsoft.Extensions.Options.Options.Create(new StorageOptions
        {
            UploadDirectory = env.UploadDirectory,
            MaxFileSizeBytes = 10 * 1024 * 1024
        });
        var ocrOptions = Microsoft.Extensions.Options.Options.Create(new OcrOptions
        {
            Enabled = false
        });

        return new DocumentService(
            env.DbContext,
            new FileValidationService(storageOptions),
            new PdfTextExtractor(),
            new DocxTextExtractor(),
            new PlainTextExtractor(),
            new TesseractOcrService(ocrOptions),
            new TextChunker(),
            storageOptions,
            env.WebHostEnvironment);
    }

    [Fact]
    public async Task DocumentUploadAndDelete_PersistsAndRemovesChunksAndPhysicalFile()
    {
        using var env = new TempPrismEnvironment();
        var docService = CreateDocumentService(env);

        var pdfPath = env.CreateSamplePdf(
            "database_systems.pdf",
            "SQLite stores relational tables inside a single cross-platform file.",
            "Entity Framework Core maps C# entities to SQLite tables.");

        await using var stream = File.OpenRead(pdfPath);
        var upload = await docService.UploadAndProcessAsync("database_systems.pdf", stream, stream.Length);

        Assert.True(upload.Success);
        Assert.NotNull(upload.Document);
        Assert.Equal(ProcessingStatus.Processed, upload.Document!.ProcessingStatus);

        var storedFilePath = Path.Combine(env.UploadDirectory, upload.Document.StoredFileName);
        Assert.True(File.Exists(storedFilePath));

        var chunkCount = await env.DbContext.DocumentChunks.CountAsync();
        Assert.Equal(2, chunkCount);

        var deleted = await docService.DeleteAsync(upload.Document.Id);
        Assert.True(deleted);
        Assert.Equal(0, await env.DbContext.Documents.CountAsync());
        Assert.Equal(0, await env.DbContext.DocumentChunks.CountAsync());
        Assert.False(File.Exists(storedFilePath));
    }

    [Fact]
    public async Task SearchRanking_RanksMostRelevantPassageFirst()
    {
        using var env = new TempPrismEnvironment();
        var docService = CreateDocumentService(env);

        var txt1 = env.CreateSampleTxt(
            "networking.txt",
            "TCP provides reliable ordered byte streams over IP networks using congestion control.");
        var txt2 = env.CreateSampleTxt(
            "algorithms.txt",
            "Binary search finds an element in a sorted array in logarithmic time. Binary search divides the interval in half.");

        await using (var s1 = File.OpenRead(txt1))
        {
            await docService.UploadAndProcessAsync("networking.txt", s1, s1.Length);
        }

        await using (var s2 = File.OpenRead(txt2))
        {
            await docService.UploadAndProcessAsync("algorithms.txt", s2, s2.Length);
        }

        var searchService = new Bm25SearchService(env.DbContext);
        var response = await searchService.SearchAsync("binary search sorted array");

        Assert.NotEmpty(response.Hits);
        Assert.Equal("algorithms.txt", response.Hits[0].DocumentName);
        Assert.Contains("binary", response.Hits[0].MatchedTerms, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(response.Hits[0].SnippetSegments, s => s.IsHighlighted);
    }

    [Fact]
    public async Task ImageUploadWithoutOcr_PreservesPreviewWithoutFabricatingText()
    {
        using var env = new TempPrismEnvironment();
        var docService = CreateDocumentService(env);

        // Minimal valid 1x1 PNG bytes
        var pngBytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        await using var pngStream = new MemoryStream(pngBytes);

        var upload = await docService.UploadAndProcessAsync("diagram.png", pngStream, pngStream.Length);

        Assert.True(upload.Success);
        Assert.NotNull(upload.Document);
        Assert.Equal(ProcessingStatus.TextUnavailable, upload.Document!.ProcessingStatus);
        Assert.Equal(string.Empty, upload.Document.ExtractedText);
        Assert.Equal(0, await env.DbContext.DocumentChunks.CountAsync());

        var preview = await docService.OpenImagePreviewAsync(upload.Document.Id);
        Assert.NotNull(preview);
        Assert.Equal("image/png", preview!.Value.ContentType);
        await preview.Value.Stream.DisposeAsync();

        Assert.True(await docService.DeleteAsync(upload.Document.Id));
    }

    [Fact]
    public async Task DuplicateAndTraversalFilenames_AreSanitizedAndStoredIndependently()
    {
        using var env = new TempPrismEnvironment();
        var docService = CreateDocumentService(env);

        await using var s1 = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("First note about SQLite indexing."));
        await using var s2 = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("Second note about BM25 ranking."));

        var r1 = await docService.UploadAndProcessAsync("../../notes.txt", s1, s1.Length);
        var r2 = await docService.UploadAndProcessAsync("notes.txt", s2, s2.Length);

        Assert.True(r1.Success);
        Assert.True(r2.Success);
        Assert.Equal("notes.txt", r1.Document!.OriginalFileName);
        Assert.Equal("notes.txt", r2.Document!.OriginalFileName);
        Assert.NotEqual(r1.Document.StoredFileName, r2.Document.StoredFileName);
        Assert.Equal(2, await env.DbContext.Documents.CountAsync());
    }

    [Fact]
    public async Task EmptySearchAndMultiTermRankingAndSearchHistory_BehavePredictably()
    {
        using var env = new TempPrismEnvironment();
        var docService = CreateDocumentService(env);

        var t1 = env.CreateSampleTxt("single_term.txt", "Index index index only mentions index repeatedly.");
        var t2 = env.CreateSampleTxt("multi_term.txt", "Distributed consensus and SQLite index design work together cleanly.");

        await using (var s1 = File.OpenRead(t1)) await docService.UploadAndProcessAsync("single_term.txt", s1, s1.Length);
        await using (var s2 = File.OpenRead(t2)) await docService.UploadAndProcessAsync("multi_term.txt", s2, s2.Length);

        var searchService = new Bm25SearchService(env.DbContext);

        var emptyResult = await searchService.SearchAsync("   ");
        Assert.Empty(emptyResult.Hits);
        Assert.Equal(2, emptyResult.TotalIndexedChunks);

        var multiResult = await searchService.SearchAsync("distributed consensus index");
        Assert.NotEmpty(multiResult.Hits);
        Assert.Equal("multi_term.txt", multiResult.Hits[0].DocumentName);

        var historyService = new SearchHistoryService(env.DbContext);
        await historyService.RecordSearchAsync("distributed consensus index", multiResult.Hits.Count);
        await historyService.RecordSearchAsync("distributed consensus index", multiResult.Hits.Count);

        var recent = await historyService.GetRecentSearchesAsync();
        var entry = Assert.Single(recent);
        Assert.Equal("distributed consensus index", entry.Query);
        Assert.Equal(multiResult.Hits.Count, entry.ResultCount);
    }

    [Fact]
    public async Task LegacyV1DatabaseMigration_PreservesRecordsAndPopulatesCitationSnapshots()
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"prism_legacy_{Guid.NewGuid():N}.db");
        try
        {
            await using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={tempDbPath}"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText =
                    """
                    CREATE TABLE "Documents" (
                        "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "OriginalFileName" TEXT NOT NULL,
                        "StoredFileName" TEXT NOT NULL,
                        "FileExtension" TEXT NOT NULL,
                        "ContentType" TEXT NOT NULL,
                        "FileSize" INTEGER NOT NULL,
                        "StoragePath" TEXT NOT NULL,
                        "ExtractedText" TEXT NOT NULL,
                        "ProcessingStatus" INTEGER NOT NULL,
                        "ProcessingMessage" TEXT NOT NULL,
                        "PageCount" INTEGER NULL,
                        "UploadedAt" TEXT NOT NULL
                    );
                    CREATE TABLE "DocumentChunks" (
                        "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "DocumentId" INTEGER NOT NULL,
                        "Content" TEXT NOT NULL,
                        "ChunkIndex" INTEGER NOT NULL,
                        "PageNumber" INTEGER NULL,
                        "WordCount" INTEGER NOT NULL,
                        "CreatedAt" TEXT NOT NULL,
                        CONSTRAINT "FK_DocumentChunks_Documents_DocumentId" FOREIGN KEY ("DocumentId") REFERENCES "Documents" ("Id") ON DELETE CASCADE
                    );
                    CREATE TABLE "QueryHistories" (
                        "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Question" TEXT NOT NULL,
                        "Answer" TEXT NOT NULL,
                        "AnswerMode" INTEGER NOT NULL,
                        "ModelUsed" TEXT NULL,
                        "CreatedAt" TEXT NOT NULL
                    );
                    CREATE TABLE "QuerySources" (
                        "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "QueryHistoryId" INTEGER NOT NULL,
                        "DocumentChunkId" INTEGER NOT NULL,
                        "RelevanceScore" REAL NOT NULL,
                        "Rank" INTEGER NOT NULL
                    );
                    INSERT INTO "Documents" VALUES (1, 'legacy_notes.txt', 'abc.txt', '.txt', 'text/plain', 42, 'abc.txt', 'Legacy content about SQLite.', 1, 'OK', NULL, '2026-12-01T00:00:00Z');
                    INSERT INTO "DocumentChunks" VALUES (1, 1, 'Legacy content about SQLite.', 0, 2, 4, '2026-12-01T00:00:00Z');
                    INSERT INTO "QueryHistories" VALUES (1, 'What is legacy?', 'Answer [Source 1]', 0, NULL, '2026-12-01T00:00:00Z');
                    INSERT INTO "QuerySources" VALUES (1, 1, 1, 3.14, 1);
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            var options = new DbContextOptionsBuilder<PRISM.Web.Data.PrismDbContext>()
                .UseSqlite($"Data Source={tempDbPath}")
                .Options;
            await using var db = new PRISM.Web.Data.PrismDbContext(options);
            await PRISM.Web.Data.PrismDatabaseMigrator.EnsureInitializedAndMigratedAsync(db);

            var migratedSource = await db.QuerySources.SingleAsync();
            Assert.Equal("legacy_notes.txt", migratedSource.DocumentNameSnapshot);
            Assert.Equal(1, migratedSource.DocumentIdSnapshot);
            Assert.Equal(2, migratedSource.PageNumberSnapshot);
            Assert.Contains("Legacy content about SQLite.", migratedSource.ExcerptSnapshot);

            // Deleting the legacy document must now preserve the snapshot with DocumentChunkId == null
            var doc = await db.Documents.SingleAsync();
            db.Documents.Remove(doc);
            await db.SaveChangesAsync();

            var preservedSource = await db.QuerySources.AsNoTracking().SingleAsync();
            Assert.Null(preservedSource.DocumentChunkId);
            Assert.Equal("legacy_notes.txt", preservedSource.DocumentNameSnapshot);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(tempDbPath)) File.Delete(tempDbPath);
        }
    }

    [Fact]
    public async Task ReindexDocumentAndMetadataFilter_UpdatesChunksAndFiltersByExtension()
    {
        using var env = new TempPrismEnvironment();
        var docService = CreateDocumentService(env);

        var txtPath = env.CreateSampleTxt("guide.txt", "PRISM indexes text passages and supports re-indexing.");
        var pdfPath = env.CreateSamplePdf("slides.pdf", "PRISM supports PDF extraction and metadata filtering.");

        await using (var s1 = File.OpenRead(txtPath)) await docService.UploadAndProcessAsync("guide.txt", s1, s1.Length);
        await using (var s2 = File.OpenRead(pdfPath)) await docService.UploadAndProcessAsync("slides.pdf", s2, s2.Length);

        var txtDoc = (await docService.GetAllSummariesAsync()).First(d => d.OriginalFileName == "guide.txt");
        var reindexed = await docService.ReindexAsync(txtDoc.Id);
        Assert.True(reindexed.Success);
        Assert.Contains("Re-indexed", reindexed.Message);

        var search = new Bm25SearchService(env.DbContext);
        var pdfOnly = await search.SearchAsync("PRISM", fileExtensionFilter: ".pdf");
        var hit = Assert.Single(pdfOnly.Hits);
        Assert.Equal("slides.pdf", hit.DocumentName);
    }

    [Fact]
    public async Task SearchRanking_BoostsExactPhraseMatchesAboveScatteredTerms()
    {
        using var env = new TempPrismEnvironment();
        var docService = CreateDocumentService(env);

        var scatteredPath = env.CreateSampleTxt(
            "scattered.txt",
            "Knowledge discovery across local files improves search. Neural ranking and retrieval appear separately from synthesis workflows.");
        var exactPhrasePath = env.CreateSampleTxt(
            "exact_phrase.txt",
            "PRISM builds a personal knowledge discovery hub using retrieval and synthesis.");

        await using (var s1 = File.OpenRead(scatteredPath)) await docService.UploadAndProcessAsync("scattered.txt", s1, s1.Length);
        await using (var s2 = File.OpenRead(exactPhrasePath)) await docService.UploadAndProcessAsync("exact_phrase.txt", s2, s2.Length);

        var search = new Bm25SearchService(env.DbContext);
        var result = await search.SearchAsync("knowledge discovery");
        Assert.Equal(2, result.Hits.Count);
        Assert.Equal("exact_phrase.txt", result.Hits[0].DocumentName);
    }
}
