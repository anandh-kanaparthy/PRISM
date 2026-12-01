using Microsoft.AspNetCore.Mvc.RazorPages;
using PRISM.Web.Services.AI;
using PRISM.Web.Services.Documents;
using PRISM.Web.Services.Extraction;

namespace PRISM.Web.Pages;

public class IndexModel : PageModel
{
    private readonly IDocumentService _documentService;
    private readonly IAnswerGenerationService _answerService;
    private readonly IOcrService _ocrService;

    public IndexModel(
        IDocumentService documentService,
        IAnswerGenerationService answerService,
        IOcrService ocrService)
    {
        _documentService = documentService;
        _answerService = answerService;
        _ocrService = ocrService;
    }

    public DashboardStatsDto Stats { get; private set; } = new(0, 0, 0, 0, Array.Empty<DocumentSummaryDto>());
    public bool IsAiConfigured { get; private set; }
    public string? ConfiguredModel { get; private set; }
    public bool IsOcrAvailable { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Stats = await _documentService.GetDashboardStatsAsync(cancellationToken);
        IsAiConfigured = _answerService.IsAiConfigured();
        ConfiguredModel = _answerService.ConfiguredModelName;
        IsOcrAvailable = _ocrService.IsAvailable();
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }
}
