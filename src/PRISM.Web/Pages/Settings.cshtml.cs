using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PRISM.Web.Options;
using PRISM.Web.Services.AI;
using PRISM.Web.Services.Extraction;

namespace PRISM.Web.Pages;

public class SettingsModel : PageModel
{
    private readonly IAiSettingsStore _settingsStore;
    private readonly IDualProviderAnswerService _answerService;
    private readonly IOcrService _ocrService;

    public SettingsModel(
        IAiSettingsStore settingsStore,
        IDualProviderAnswerService answerService,
        IOcrService ocrService)
    {
        _settingsStore = settingsStore;
        _answerService = answerService;
        _ocrService = ocrService;
    }

    [BindProperty]
    public string ActiveProvider { get; set; } = "Auto";

    [BindProperty]
    public string GeminiModel { get; set; } = "gemini-2.5-flash";

    [BindProperty]
    public string? GeminiApiKey { get; set; }

    [BindProperty]
    public string GroqModel { get; set; } = "llama-3.3-70b-versatile";

    [BindProperty]
    public string? GroqApiKey { get; set; }

    public EffectiveAiSettings CurrentSettings { get; private set; } = null!;
    public bool IsOcrAvailable { get; private set; }
    public string? OcrExecutablePath { get; private set; }

    [TempData]
    public string? StatusMessage { get; set; }

    [TempData]
    public bool StatusIsError { get; set; }

    public IActionResult OnGet()
    {
        if (!IsLocalLoopbackRequest())
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        LoadViewState();
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken cancellationToken)
    {
        if (!IsLocalLoopbackRequest())
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        await _settingsStore.SaveSettingsAsync(
            new AiSettingsUpdateRequest(
                ActiveProvider,
                GroqModel,
                GroqApiKey,
                GeminiModel,
                GeminiApiKey),
            cancellationToken);

        StatusIsError = false;
        StatusMessage = "AI provider settings saved securely in encrypted local storage.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostTestAsync(AiProviderKind provider, CancellationToken cancellationToken)
    {
        if (!IsLocalLoopbackRequest())
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var modelOverride = provider == AiProviderKind.Gemini ? GeminiModel : GroqModel;
        var keyOverride = provider == AiProviderKind.Gemini ? GeminiApiKey : GroqApiKey;

        var result = await _answerService.TestConnectivityAsync(
            provider,
            modelOverride,
            keyOverride,
            cancellationToken);

        StatusIsError = !result.Success;
        StatusMessage = result.Message;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostClearKeyAsync(AiProviderKind provider, CancellationToken cancellationToken)
    {
        if (!IsLocalLoopbackRequest())
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        await _settingsStore.ClearStoredApiKeyAsync(provider, cancellationToken);
        StatusIsError = false;
        StatusMessage = $"Cleared locally stored encrypted API key for {provider}. Environment/user-secret keys remain unaffected.";
        return RedirectToPage();
    }

    private void LoadViewState()
    {
        CurrentSettings = _settingsStore.GetEffectiveSettings();
        ActiveProvider = CurrentSettings.ActiveSelection;
        GeminiModel = CurrentSettings.Gemini.Model;
        GroqModel = CurrentSettings.Groq.Model;
        IsOcrAvailable = _ocrService.IsAvailable();
        OcrExecutablePath = _ocrService.ResolveExecutablePath();
    }

    private bool IsLocalLoopbackRequest()
    {
        var remoteIp = HttpContext.Connection.RemoteIpAddress;
        return remoteIp is null || IPAddress.IsLoopback(remoteIp);
    }
}
