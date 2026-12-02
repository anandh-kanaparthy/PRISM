using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace PRISM.Web.Services.Extraction;

public interface IPdfTextExtractor
{
    Task<ExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default);
}

public partial class PdfTextExtractor : IPdfTextExtractor
{
    private readonly IOcrService? _ocrService;

    public PdfTextExtractor(IOcrService? ocrService = null)
    {
        _ocrService = ocrService;
    }

    public async Task<ExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default)
    {
        try
        {
            using var document = PdfDocument.Open(filePath);
            var pages = new List<ExtractedPage>();
            var ocrPagesCount = 0;
            var sawEmbeddedImagesWithoutText = false;

            foreach (var page in document.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();

                var rawText = ContentOrderTextExtractor.GetText(page);
                if (string.IsNullOrWhiteSpace(rawText))
                {
                    rawText = page.Text;
                }

                var normalized = NormalizeWhitespace(rawText);
                if (!string.IsNullOrWhiteSpace(normalized))
                {
                    pages.Add(new ExtractedPage(page.Number, normalized));
                    continue;
                }

                // Page has no selectable text: inspect embedded images for optional OCR
                var images = page.GetImages().ToList();
                if (images.Count == 0)
                {
                    continue;
                }

                sawEmbeddedImagesWithoutText = true;
                if (_ocrService is null || !_ocrService.IsAvailable())
                {
                    continue;
                }

                var ocrBuilder = new StringBuilder();
                foreach (var image in images)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    byte[]? bytes = null;
                    var ext = ".png";

                    if (image.TryGetPng(out var pngBytes) && pngBytes is { Length: > 0 })
                    {
                        bytes = pngBytes;
                        ext = ".png";
                    }
                    else if (!image.RawBytes.IsEmpty)
                    {
                        bytes = image.RawBytes.ToArray();
                        ext = ".jpg";
                    }

                    if (bytes is null)
                    {
                        continue;
                    }

                    var ocrResult = await _ocrService.ExtractTextFromImageBytesAsync(bytes, ext, cancellationToken);
                    if (ocrResult.Success && !string.IsNullOrWhiteSpace(ocrResult.ExtractedText))
                    {
                        ocrBuilder.AppendLine(ocrResult.ExtractedText);
                    }
                }

                var ocrNormalized = NormalizeWhitespace(ocrBuilder.ToString());
                if (!string.IsNullOrWhiteSpace(ocrNormalized))
                {
                    pages.Add(new ExtractedPage(page.Number, ocrNormalized));
                    ocrPagesCount++;
                }
            }

            if (pages.Count == 0)
            {
                if (sawEmbeddedImagesWithoutText)
                {
                    var message = _ocrService?.IsAvailable() == true
                        ? "No readable text could be extracted from the scanned images in this PDF."
                        : "This PDF contains scanned images without selectable text. Install/configure Tesseract OCR to extract text from scanned PDFs.";
                    return ExtractionResult.TextUnavailable(message);
                }

                return ExtractionResult.Failed(
                    "No selectable text was found in this PDF. The document may be empty.");
            }

            var statusSummary = ocrPagesCount > 0
                ? $"Extracted text from {pages.Count} of {document.NumberOfPages} PDF page(s) ({ocrPagesCount} via OCR)."
                : $"Extracted text from {pages.Count} of {document.NumberOfPages} PDF page(s).";

            return ExtractionResult.Succeeded(pages, document.NumberOfPages, statusSummary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return ExtractionResult.Failed(
                "Unable to read this PDF file. Ensure it is a valid, unencrypted PDF document.");
        }
    }

    private static string NormalizeWhitespace(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var cleaned = text.Replace("\r\n", "\n").Replace('\r', '\n');
        cleaned = MultiSpaceRegex().Replace(cleaned, " ");
        cleaned = MultiNewlineRegex().Replace(cleaned, "\n\n");
        return cleaned.Trim();
    }

    [GeneratedRegex(@"[^\S\n]+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultiNewlineRegex();
}
