using Microsoft.AspNetCore.Mvc.RazorPages;
using PRISM.Web.Services.AI;
using PRISM.Web.Services.Documents;
using PRISM.Web.Services.Extraction;
using PRISM.Web.Services.Search;

namespace PRISM.Web.Pages;

public class IndexModel : PageModel
{
    private readonly IDocumentService _documentService;
    private readonly IAnswerGenerationService _answerService;
    private readonly IOcrService _ocrService;
    private readonly ISearchHistoryService _searchHistoryService;
    private readonly IAskKnowledgeService _askKnowledgeService;

    public IndexModel(
        IDocumentService documentService,
        IAnswerGenerationService answerService,
        IOcrService ocrService,
        ISearchHistoryService searchHistoryService,
        IAskKnowledgeService askKnowledgeService)
    {
        _documentService = documentService;
        _answerService = answerService;
        _ocrService = ocrService;
        _searchHistoryService = searchHistoryService;
        _askKnowledgeService = askKnowledgeService;
    }

    public DashboardStatsDto Stats { get; private set; } = new(0, 0, 0, 0, 0, 0, Array.Empty<DocumentSummaryDto>());
    public IReadOnlyList<SearchHistoryItemDto> RecentSearches { get; private set; } = Array.Empty<SearchHistoryItemDto>();
    public IReadOnlyList<QueryHistoryDto> RecentQuestions { get; private set; } = Array.Empty<QueryHistoryDto>();
    public bool IsAiConfigured { get; private set; }
    public string? ActiveProviderName { get; private set; }
    public string? ConfiguredModel { get; private set; }
    public ProviderVerificationState VerificationState { get; private set; }
    public bool IsOcrAvailable { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Stats = await _documentService.GetDashboardStatsAsync(cancellationToken);
        RecentSearches = await _searchHistoryService.GetRecentSearchesAsync(5, cancellationToken);
        RecentQuestions = await _askKnowledgeService.GetRecentHistoryAsync(4, cancellationToken);
        IsAiConfigured = _answerService.IsAiConfigured();
        ActiveProviderName = _answerService.ActiveProviderName;
        ConfiguredModel = _answerService.ConfiguredModelName;
        VerificationState = _answerService.ActiveProviderVerificationState;
        IsOcrAvailable = _ocrService.IsAvailable();
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }
}
