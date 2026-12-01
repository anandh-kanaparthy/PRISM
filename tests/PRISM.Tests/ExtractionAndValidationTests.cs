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
}
