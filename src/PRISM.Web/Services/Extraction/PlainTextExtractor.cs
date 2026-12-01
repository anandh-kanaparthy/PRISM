using System.Text;

namespace PRISM.Web.Services.Extraction;

public interface IPlainTextExtractor
{
    Task<ExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default);
}

public class PlainTextExtractor : IPlainTextExtractor
{
    public async Task<ExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default)
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var content = await reader.ReadToEndAsync(cancellationToken);
            var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

            if (string.IsNullOrWhiteSpace(normalized))
            {
                return ExtractionResult.Failed("The text file is empty.");
            }

            return ExtractionResult.Succeeded(
                new[] { new ExtractedPage(null, normalized) },
                null,
                "Extracted plain text content.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return ExtractionResult.Failed("Unable to read this text file.");
        }
    }
}
