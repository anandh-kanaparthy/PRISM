using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using PRISM.Web.Options;
using PRISM.Web.Services.Documents;
using PRISM.Web.Services.Extraction;

namespace PRISM.Web.Pages;

public class DocumentsModel : PageModel
{
    private readonly IDocumentService _documentService;
    private readonly IOcrService _ocrService;
    private readonly StorageOptions _storageOptions;

    public DocumentsModel(
        IDocumentService documentService,
        IOcrService ocrService,
        IOptions<StorageOptions> storageOptions)
    {
        _documentService = documentService;
        _ocrService = ocrService;
        _storageOptions = storageOptions.Value;
    }

    public IReadOnlyList<DocumentSummaryDto> Documents { get; private set; } = Array.Empty<DocumentSummaryDto>();
    public DocumentDetailDto? SelectedDocument { get; private set; }
    public bool IsOcrAvailable { get; private set; }
    public double MaxFileSizeMb { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? Filter { get; set; }

    [TempData]
    public string? StatusMessage { get; set; }

    [TempData]
    public bool StatusIsError { get; set; }

    public async Task OnGetAsync(int? viewId, CancellationToken cancellationToken)
    {
        await LoadPageDataAsync(viewId, cancellationToken);
    }

    public async Task<IActionResult> OnPostUploadAsync(List<IFormFile> files, CancellationToken cancellationToken)
    {
        if (files == null || files.Count == 0)
        {
            StatusIsError = true;
            StatusMessage = "Please select at least one file to upload.";
            return RedirectToPage();
        }

        var succeeded = 0;
        var failedMessages = new List<string>();
        var lastDocId = (int?)null;

        foreach (var file in files)
        {
            await using var stream = file.OpenReadStream();
            var result = await _documentService.UploadAndProcessAsync(
                file.FileName,
                stream,
                file.Length,
                cancellationToken);

            if (result.Success && result.Document is not null)
            {
                succeeded++;
                lastDocId = result.Document.Id;
                if (result.Document.ProcessingStatus == Models.ProcessingStatus.Failed)
                {
                    failedMessages.Add($"{file.FileName}: {result.Message}");
                }
            }
            else
            {
                failedMessages.Add($"{file.FileName}: {result.Message}");
            }
        }

        if (failedMessages.Count == 0)
        {
            StatusIsError = false;
            StatusMessage = succeeded == 1
                ? "Document uploaded and processed successfully."
                : $"{succeeded} documents uploaded and processed successfully.";
        }
        else if (succeeded > 0)
        {
            StatusIsError = true;
            StatusMessage = $"Uploaded {succeeded} file(s) with notices: {string.Join(" | ", failedMessages)}";
        }
        else
        {
            StatusIsError = true;
            StatusMessage = string.Join(" | ", failedMessages);
        }

        return lastDocId.HasValue
            ? RedirectToPage(new { viewId = lastDocId.Value })
            : RedirectToPage();
    }

    public async Task<IActionResult> OnPostReindexAsync(int documentId, CancellationToken cancellationToken)
    {
        var result = await _documentService.ReindexAsync(documentId, cancellationToken);
        StatusIsError = !result.Success || result.Document?.ProcessingStatus == Models.ProcessingStatus.Failed;
        StatusMessage = result.Message;
        return result.Success
            ? RedirectToPage(new { viewId = documentId })
            : RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int documentId, CancellationToken cancellationToken)
    {
        var deleted = await _documentService.DeleteAsync(documentId, cancellationToken);
        if (deleted)
        {
            StatusIsError = false;
            StatusMessage = "Document and all associated indexed passages were deleted.";
        }
        else
        {
            StatusIsError = true;
            StatusMessage = "The selected document could not be found.";
        }

        return RedirectToPage();
    }

    private async Task LoadPageDataAsync(int? viewId, CancellationToken cancellationToken)
    {
        var allDocs = await _documentService.GetAllSummariesAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(Filter))
        {
            var term = Filter.Trim();
            Documents = allDocs
                .Where(d =>
                    d.OriginalFileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    d.FileExtension.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    d.ProcessingStatus.ToString().Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        else
        {
            Documents = allDocs;
        }

        IsOcrAvailable = _ocrService.IsAvailable();
        MaxFileSizeMb = Math.Round(_storageOptions.MaxFileSizeBytes / (1024.0 * 1024.0), 1);

        if (viewId.HasValue)
        {
            SelectedDocument = await _documentService.GetDetailAsync(viewId.Value, cancellationToken);
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }
}
