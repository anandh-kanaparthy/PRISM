using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PRISM.Web.Services.AI;
using PRISM.Web.Services.Documents;

namespace PRISM.Web.Pages;

public class AskModel : PageModel
{
    private readonly IAskKnowledgeService _askService;
    private readonly IAnswerGenerationService _answerService;
    private readonly IDocumentService _documentService;

    public AskModel(
        IAskKnowledgeService askService,
        IAnswerGenerationService answerService,
        IDocumentService documentService)
    {
        _askService = askService;
        _answerService = answerService;
        _documentService = documentService;
    }

    [BindProperty]
    public string Question { get; set; } = string.Empty;

    public IReadOnlyList<QueryHistoryDto> History { get; private set; } = Array.Empty<QueryHistoryDto>();
    public bool IsAiConfigured { get; private set; }
    public string? ActiveProviderName { get; private set; }
    public string? ConfiguredModel { get; private set; }
    public ProviderVerificationState VerificationState { get; private set; }
    public int IndexedChunksCount { get; private set; }

    [TempData]
    public string? ErrorMessage { get; set; }

    [TempData]
    public string? NoticeMessage { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadStateAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostAskAsync(CancellationToken cancellationToken)
    {
        var result = await _askService.AskAsync(Question, cancellationToken);
        if (!result.Success)
        {
            ErrorMessage = result.ErrorMessage ?? "Unable to process your question.";
            return RedirectToPage();
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostClearHistoryAsync(CancellationToken cancellationToken)
    {
        var cleared = await _askService.ClearHistoryAsync(cancellationToken);
        NoticeMessage = cleared ? "Question history cleared." : "History is already empty.";
        return RedirectToPage();
    }

    private async Task LoadStateAsync(CancellationToken cancellationToken)
    {
        History = await _askService.GetRecentHistoryAsync(20, cancellationToken);
        IsAiConfigured = _answerService.IsAiConfigured();
        ActiveProviderName = _answerService.ActiveProviderName;
        ConfiguredModel = _answerService.ConfiguredModelName;
        VerificationState = _answerService.ActiveProviderVerificationState;
        var stats = await _documentService.GetDashboardStatsAsync(cancellationToken);
        IndexedChunksCount = stats.TotalChunks;
    }
}
