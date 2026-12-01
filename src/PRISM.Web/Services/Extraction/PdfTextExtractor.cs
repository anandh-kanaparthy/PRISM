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
    public Task<ExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            try
            {
                using var document = PdfDocument.Open(filePath);
                var pages = new List<ExtractedPage>();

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
                    }
                }

                if (pages.Count == 0)
                {
                    return ExtractionResult.Failed(
                        "No selectable text was found in this PDF. It may be empty or scanned as images.");
                }

                return ExtractionResult.Succeeded(
                    pages,
                    document.NumberOfPages,
                    $"Extracted text from {pages.Count} of {document.NumberOfPages} PDF page(s).");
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
        }, cancellationToken);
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
