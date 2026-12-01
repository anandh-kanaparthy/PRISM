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
}
