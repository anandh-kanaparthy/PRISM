using System.Text;
using Microsoft.Extensions.Options;
using PRISM.Tests.TestHelpers;
using PRISM.Web.Options;
using PRISM.Web.Services.Documents;
using PRISM.Web.Services.Extraction;

namespace PRISM.Tests;

public class ExtractionAndValidationTests
{
    [Fact]
    public async Task PdfExtraction_ExtractsMultiPageTextWithPageNumbers()
    {
        using var env = new TempPrismEnvironment();
        var pdfPath = env.CreateSamplePdf(
            "lecture_notes.pdf",
            "Distributed consensus algorithms ensure reliability across nodes.",
            "Raft splits consensus into leader election and log replication.");

        var extractor = new PdfTextExtractor();
        var result = await extractor.ExtractAsync(pdfPath);

        Assert.True(result.Success);
        Assert.Equal(2, result.PageCount);
        Assert.Equal(2, result.Pages.Count);
        Assert.Equal(1, result.Pages[0].PageNumber);
        Assert.Contains("Distributed consensus", result.Pages[0].Text);
        Assert.Equal(2, result.Pages[1].PageNumber);
        Assert.Contains("leader election", result.Pages[1].Text);
    }

    [Fact]
    public async Task DocxExtraction_ExtractsParagraphText()
    {
        using var env = new TempPrismEnvironment();
        var docxPath = env.CreateSampleDocx(
            "project_overview.docx",
            "PRISM is a multimodal knowledge discovery hub.",
            "It processes PDF, DOCX, and plain text documents locally.");

        var extractor = new DocxTextExtractor();
        var result = await extractor.ExtractAsync(docxPath);

        Assert.True(result.Success);
        Assert.Contains("multimodal knowledge discovery hub", result.ExtractedText);
        Assert.Contains("plain text documents", result.ExtractedText);
    }

    [Fact]
    public async Task TxtExtraction_ExtractsUtf8Content()
    {
        using var env = new TempPrismEnvironment();
        var txtPath = env.CreateSampleTxt(
            "research_summary.txt",
            "BM25 ranking weights term frequency and inverse document frequency.");

        var extractor = new PlainTextExtractor();
        var result = await extractor.ExtractAsync(txtPath);

        Assert.True(result.Success);
        Assert.Contains("BM25 ranking", result.ExtractedText);
    }

    [Fact]
    public async Task FileValidation_RejectsUnsupportedEmptyOversizedAndDisguisedFiles()
    {
        var validator = new FileValidationService(Microsoft.Extensions.Options.Options.Create(new StorageOptions
        {
            MaxFileSizeBytes = 1024 // 1 KB for test
        }));

        // Unsupported extension
        await using var exeStream = new MemoryStream(Encoding.UTF8.GetBytes("MZ fake binary"));
        var unsupported = await validator.ValidateUploadAsync("malware.exe", exeStream, exeStream.Length);
        Assert.False(unsupported.IsValid);

        // Empty file
        await using var emptyStream = new MemoryStream();
        var empty = await validator.ValidateUploadAsync("empty.txt", emptyStream, 0);
        Assert.False(empty.IsValid);

        // Oversized file
        await using var bigStream = new MemoryStream(new byte[2048]);
        var oversized = await validator.ValidateUploadAsync("large.txt", bigStream, bigStream.Length);
        Assert.False(oversized.IsValid);

        // Fake PDF (plain text renamed to .pdf)
        await using var fakePdfStream = new MemoryStream(Encoding.UTF8.GetBytes("Not actually a PDF header"));
        var fakePdf = await validator.ValidateUploadAsync("spoofed.pdf", fakePdfStream, fakePdfStream.Length);
        Assert.False(fakePdf.IsValid);

        // Binary null bytes disguised as .txt
        await using var binaryAsTxt = new MemoryStream(new byte[] { 0x4D, 0x5A, 0x00, 0x01, 0x02 });
        var disguisedTxt = await validator.ValidateUploadAsync("binary.txt", binaryAsTxt, binaryAsTxt.Length);
        Assert.False(disguisedTxt.IsValid);
    }

    [Fact]
    public void TextChunker_CreatesOverlappingChunksAndPreservesPageNumbers()
    {
        var words = Enumerable.Range(1, 1000).Select(i => $"word{i}").ToArray();
        var longPageText = string.Join(' ', words);

        var chunker = new TextChunker();
        var chunks = chunker.ChunkPages(
            new[] { new ExtractedPage(3, longPageText) },
            targetWords: 450,
            overlapWords: 60);

        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c => Assert.Equal(3, c.PageNumber));
        Assert.Equal(0, chunks[0].ChunkIndex);
        Assert.Equal(1, chunks[1].ChunkIndex);
        Assert.Equal(450, chunks[0].WordCount);

        // Verify overlap: end of chunk 0 overlaps start of chunk 1
        Assert.Contains("word450", chunks[0].Content);
        Assert.Contains("word391", chunks[1].Content);
    }

    [Fact]
    public async Task CorruptedPdfAndDocx_FailGracefullyWithoutThrowing()
    {
        using var env = new TempPrismEnvironment();
        var badPdf = env.CreateSampleTxt("corrupt.pdf", "%PDF-1.4\nnot-actually-valid-xref");
        var badDocx = env.CreateSampleTxt("corrupt.docx", "PK\x03\x04corrupted-zip-body");

        var pdfResult = await new PdfTextExtractor().ExtractAsync(badPdf);
        var docxResult = await new DocxTextExtractor().ExtractAsync(badDocx);

        Assert.False(pdfResult.Success);
        Assert.False(docxResult.Success);
    }

    [Fact]
    public async Task PdfWithEmbeddedImageOnly_UsesOptionalOcrWhenAvailableOrReportsTextUnavailable()
    {
        using var env = new TempPrismEnvironment();
        var pngBytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

        var pdfPath = Path.Combine(env.RootDirectory, "scanned.pdf");
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        page.AddPng(pngBytes, new UglyToad.PdfPig.Core.PdfRectangle(50, 500, 150, 600));
        File.WriteAllBytes(pdfPath, builder.Build());

        // Unavailable OCR -> TextUnavailable without fabricating text
        var withoutOcr = await new PdfTextExtractor(new FakeOcrService(available: false, extractedText: null))
            .ExtractAsync(pdfPath);
        Assert.False(withoutOcr.Success);
        Assert.True(withoutOcr.IsTextUnavailable);
        Assert.Equal(string.Empty, withoutOcr.ExtractedText);

        // Available OCR -> Extracts text and preserves PageNumber 1
        var withOcr = await new PdfTextExtractor(new FakeOcrService(available: true, extractedText: "Scanned lecture notes on SQLite"))
            .ExtractAsync(pdfPath);
        Assert.True(withOcr.Success);
        Assert.Single(withOcr.Pages);
        Assert.Equal(1, withOcr.Pages[0].PageNumber);
        Assert.Contains("Scanned lecture notes on SQLite", withOcr.ExtractedText);

        // Mixed PDF (Page 1 text + Page 2 scanned image) -> extracts both preserving exact page numbers
        var mixedPdfPath = Path.Combine(env.RootDirectory, "mixed.pdf");
        var mixedBuilder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = mixedBuilder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var textPage = mixedBuilder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        textPage.AddText("Selectable text on page one.", 12, new UglyToad.PdfPig.Core.PdfPoint(40, 740), font);
        var imgPage = mixedBuilder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        imgPage.AddPng(pngBytes, new UglyToad.PdfPig.Core.PdfRectangle(50, 500, 150, 600));
        File.WriteAllBytes(mixedPdfPath, mixedBuilder.Build());

        var mixedResult = await new PdfTextExtractor(new FakeOcrService(available: true, extractedText: "OCR text from page two."))
            .ExtractAsync(mixedPdfPath);
        Assert.True(mixedResult.Success);
        Assert.Equal(2, mixedResult.Pages.Count);
        Assert.Equal(1, mixedResult.Pages[0].PageNumber);
        Assert.Contains("Selectable text on page one", mixedResult.Pages[0].Text);
        Assert.Equal(2, mixedResult.Pages[1].PageNumber);
        Assert.Contains("OCR text from page two", mixedResult.Pages[1].Text);
    }

    private sealed class FakeOcrService : IOcrService
    {
        private readonly bool _available;
        private readonly string? _extractedText;

        public FakeOcrService(bool available, string? extractedText)
        {
            _available = available;
            _extractedText = extractedText;
        }

        public bool IsAvailable() => _available;
        public string? ResolveExecutablePath() => _available ? "tesseract" : null;

        public Task<ExtractionResult> ExtractTextFromImageAsync(string imagePath, CancellationToken cancellationToken = default)
            => Task.FromResult(_available && !string.IsNullOrWhiteSpace(_extractedText)
                ? ExtractionResult.Succeeded(new[] { new ExtractedPage(null, _extractedText) }, null, "OCR ok")
                : ExtractionResult.TextUnavailable("OCR unavailable"));

        public Task<ExtractionResult> ExtractTextFromImageBytesAsync(byte[] imageBytes, string fileExtension, CancellationToken cancellationToken = default)
            => ExtractTextFromImageAsync("memory", cancellationToken);
    }
}
