using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace PRISM.Web.Services.Extraction;

public interface IDocxTextExtractor
{
    Task<ExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default);
}

public class DocxTextExtractor : IDocxTextExtractor
{
    public Task<ExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            try
            {
                using var doc = WordprocessingDocument.Open(filePath, false);
                var body = doc.MainDocumentPart?.Document?.Body;
                if (body == null)
                {
                    return ExtractionResult.Failed("The DOCX document does not contain a readable body.");
                }

                var sb = new StringBuilder();
                foreach (var element in body.ChildElements)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (element is Paragraph paragraph)
                    {
                        var text = paragraph.InnerText.Trim();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            sb.AppendLine(text);
                        }
                    }
                    else if (element is Table table)
                    {
                        foreach (var row in table.Elements<TableRow>())
                        {
                            var cells = row.Elements<TableCell>()
                                .Select(c => c.InnerText.Trim())
                                .Where(t => !string.IsNullOrWhiteSpace(t));
                            var rowText = string.Join(" | ", cells);
                            if (!string.IsNullOrWhiteSpace(rowText))
                            {
                                sb.AppendLine(rowText);
                            }
                        }
                    }
                }

                var extracted = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(extracted))
                {
                    return ExtractionResult.Failed("The DOCX document contains no extractable text.");
                }

                return ExtractionResult.Succeeded(
                    new[] { new ExtractedPage(null, extracted) },
                    null,
                    "Extracted text from Word document.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                return ExtractionResult.Failed(
                    "Unable to read this DOCX file. Ensure it is a valid Word (.docx) document.");
            }
        }, cancellationToken);
    }
}
