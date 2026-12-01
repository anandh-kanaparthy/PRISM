namespace PRISM.Web.Services.Extraction;

public record ExtractedPage(int? PageNumber, string Text);

public record ExtractionResult(
    bool Success,
    bool IsTextUnavailable,
    string ExtractedText,
    IReadOnlyList<ExtractedPage> Pages,
    int? PageCount,
    string Message)
{
    public static ExtractionResult Succeeded(IReadOnlyList<ExtractedPage> pages, int? pageCount, string message)
    {
        var combined = string.Join(
            Environment.NewLine + Environment.NewLine,
            pages.Where(p => !string.IsNullOrWhiteSpace(p.Text)).Select(p => p.Text.Trim()));

        return new ExtractionResult(true, false, combined, pages, pageCount, message);
    }

    public static ExtractionResult TextUnavailable(string message) =>
        new(false, true, string.Empty, Array.Empty<ExtractedPage>(), null, message);

    public static ExtractionResult Failed(string message) =>
        new(false, false, string.Empty, Array.Empty<ExtractedPage>(), null, message);
}
