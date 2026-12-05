using System.Diagnostics;
using PRISM.Web.Models;
using PRISM.Web.Options;

namespace PRISM.Web.Services.AI;

public class DualProviderAnswerService : IDualProviderAnswerService
{
    private readonly IAiSettingsStore _settingsStore;
    private readonly IReadOnlyDictionary<AiProviderKind, IAiProviderAdapter> _adapters;
    private readonly IProviderHealthTracker? _healthTracker;

    public DualProviderAnswerService(
        IAiSettingsStore settingsStore,
        IEnumerable<IAiProviderAdapter> adapters,
        IProviderHealthTracker? healthTracker = null)
    {
        _settingsStore = settingsStore;
        _adapters = adapters.ToDictionary(a => a.ProviderKind);
        _healthTracker = healthTracker;
    }

    public bool IsAiConfigured()
    {
        var effective = _settingsStore.GetEffectiveSettings();
        return effective.ResolvedProvider.HasValue;
    }

    public string? ConfiguredModelName
    {
        get
        {
            var effective = _settingsStore.GetEffectiveSettings();
            return effective.ResolvedProvider switch
            {
                AiProviderKind.Groq => effective.Groq.Model,
                AiProviderKind.Gemini => effective.Gemini.Model,
                _ => null
            };
        }
    }

    public string? ActiveProviderName
    {
        get
        {
            var effective = _settingsStore.GetEffectiveSettings();
            return effective.ResolvedProvider switch
            {
                AiProviderKind.Groq => "Groq",
                AiProviderKind.Gemini => "Google Gemini",
                _ => null
            };
        }
    }

    public ProviderVerificationState ActiveProviderVerificationState
    {
        get
        {
            var effective = _settingsStore.GetEffectiveSettings();
            if (!effective.ResolvedProvider.HasValue)
            {
                return ProviderVerificationState.NotConfigured;
            }

            var cfg = effective.ResolvedProvider == AiProviderKind.Groq ? effective.Groq : effective.Gemini;
            return _healthTracker?.GetEffectiveState(cfg) ?? ProviderVerificationState.ConfiguredUntested;
        }
    }

    public async Task<AnswerGenerationResult> GenerateAnswerAsync(
        string question,
        IReadOnlyList<RetrievedPassage> passages,
        CancellationToken cancellationToken = default)
    {
        if (passages.Count == 0)
        {
            return RetrievalOnlyAnswerBuilder.Build(question, passages);
        }

        var effective = _settingsStore.GetEffectiveSettings();
        if (!effective.ResolvedProvider.HasValue)
        {
            return RetrievalOnlyAnswerBuilder.Build(
                question,
                passages,
                effective.ActiveSelection == "Auto"
                    ? null
                    : $"{effective.ActiveSelection} is selected but not configured");
        }

        var providerKind = effective.ResolvedProvider.Value;
        var providerConfig = providerKind == AiProviderKind.Groq ? effective.Groq : effective.Gemini;

        if (!_adapters.TryGetValue(providerKind, out var adapter))
        {
            return RetrievalOnlyAnswerBuilder.Build(
                question,
                passages,
                $"Provider adapter for {providerKind} is not registered");
        }

        var userPrompt = GroundedPromptBuilder.BuildUserPrompt(
            question,
            passages,
            effective.MaxContextCharacters);

        var sw = Stopwatch.StartNew();
        var response = await adapter.CompleteAsync(
            new ProviderCompletionRequest(
                providerConfig,
                GroundedPromptBuilder.SystemInstruction,
                userPrompt,
                effective.TimeoutSeconds,
                effective.MaxRetries,
                MaxOutputTokens: 4096),
            cancellationToken);
        sw.Stop();

        if (!response.Success || string.IsNullOrWhiteSpace(response.Content))
        {
            var errorReason = response.ErrorReason ?? $"{adapter.DisplayName} is temporarily unavailable";
            _healthTracker?.RecordResult(providerKind, providerConfig.Model, false, sw.ElapsedMilliseconds, errorReason);

            var fallback = RetrievalOnlyAnswerBuilder.Build(
                question,
                passages,
                errorReason);

            return fallback with { IsProviderFallback = true };
        }

        _healthTracker?.RecordResult(providerKind, providerConfig.Model, true, sw.ElapsedMilliseconds, $"Synthesized answer in {sw.ElapsedMilliseconds} ms.");
        var citationCheck = CitationValidator.ValidateAndSanitize(response.Content, passages.Count);

        return new AnswerGenerationResult(
            citationCheck.ValidatedAnswer,
            AnswerMode.AiGenerated,
            $"{adapter.DisplayName} · {providerConfig.Model}",
            null,
            adapter.DisplayName,
            IsProviderFallback: false);
    }

    public Task<ProviderConnectivityResult> TestConnectivityAsync(
        AiProviderKind provider,
        CancellationToken cancellationToken = default)
        => TestConnectivityAsync(provider, null, null, cancellationToken);

    public async Task<ProviderConnectivityResult> TestConnectivityAsync(
        AiProviderKind provider,
        string? modelOverride,
        string? apiKeyOverride,
        CancellationToken cancellationToken = default)
    {
        var (effective, baseConfig, testConfig, isUnsavedKeyOverride) = BuildTestConfig(provider, modelOverride, apiKeyOverride);

        if (!_adapters.TryGetValue(provider, out var adapter))
        {
            return new ProviderConnectivityResult(
                false,
                provider.ToString(),
                testConfig.Model,
                0,
                $"Adapter for {provider} is unavailable.");
        }

        var result = await adapter.TestConnectivityAsync(testConfig, effective.TimeoutSeconds, cancellationToken);
        if (!isUnsavedKeyOverride && string.Equals(testConfig.Model, baseConfig.Model, StringComparison.OrdinalIgnoreCase))
        {
            _healthTracker?.RecordResult(provider, testConfig.Model, result.Success, result.LatencyMs, result.Message);
        }

        return result;
    }

    public async Task<ProviderConnectivityResult> TestSampleGenerationAsync(
        AiProviderKind provider,
        string? modelOverride,
        string? apiKeyOverride,
        CancellationToken cancellationToken = default)
    {
        var (effective, baseConfig, testConfig, isUnsavedKeyOverride) = BuildTestConfig(provider, modelOverride, apiKeyOverride);

        if (!testConfig.IsConfigured)
        {
            return new ProviderConnectivityResult(
                false,
                provider == AiProviderKind.Groq ? "Groq" : "Google Gemini",
                testConfig.Model,
                0,
                testConfig.DiagnosticMessage ?? $"{provider} is not configured.");
        }

        if (!_adapters.TryGetValue(provider, out var adapter))
        {
            return new ProviderConnectivityResult(
                false,
                provider.ToString(),
                testConfig.Model,
                0,
                $"Adapter for {provider} is unavailable.");
        }

        var sw = Stopwatch.StartNew();
        var response = await adapter.CompleteAsync(
            new ProviderCompletionRequest(
                testConfig,
                "You are PRISM. Respond concisely in plain text using one short sentence.",
                "Summarize PRISM using this text: PRISM extracts PDF, DOCX, and TXT files, indexes passages with BM25, and answers with verified citations.",
                Math.Clamp(effective.TimeoutSeconds, 10, 30),
                MaxRetries: 0,
                MaxOutputTokens: 512),
            cancellationToken);
        sw.Stop();

        if (!response.Success || string.IsNullOrWhiteSpace(response.Content))
        {
            var errMsg = response.ErrorReason ?? $"{adapter.DisplayName} sample generation failed.";
            if (!isUnsavedKeyOverride && string.Equals(testConfig.Model, baseConfig.Model, StringComparison.OrdinalIgnoreCase))
            {
                _healthTracker?.RecordResult(provider, testConfig.Model, false, sw.ElapsedMilliseconds, errMsg);
            }

            return new ProviderConnectivityResult(false, adapter.DisplayName, testConfig.Model, sw.ElapsedMilliseconds, errMsg);
        }

        var preview = response.Content.ReplaceLineEndings(" ").Trim();
        if (preview.Length > 180)
        {
            preview = preview[..177] + "...";
        }

        var msg = $"{adapter.DisplayName} ({testConfig.Model}) generated sample output in {sw.ElapsedMilliseconds} ms: \"{preview}\"";
        if (!isUnsavedKeyOverride && string.Equals(testConfig.Model, baseConfig.Model, StringComparison.OrdinalIgnoreCase))
        {
            _healthTracker?.RecordResult(provider, testConfig.Model, true, sw.ElapsedMilliseconds, $"Generated sample in {sw.ElapsedMilliseconds} ms.");
        }

        return new ProviderConnectivityResult(true, adapter.DisplayName, testConfig.Model, sw.ElapsedMilliseconds, msg);
    }

    private (EffectiveAiSettings Effective, EffectiveProviderConfig BaseConfig, EffectiveProviderConfig TestConfig, bool IsUnsavedKeyOverride)
        BuildTestConfig(AiProviderKind provider, string? modelOverride, string? apiKeyOverride)
    {
        var effective = _settingsStore.GetEffectiveSettings();
        var baseConfig = provider == AiProviderKind.Groq ? effective.Groq : effective.Gemini;

        var isUnsavedKeyOverride = !string.IsNullOrWhiteSpace(apiKeyOverride);
        var effectiveModel = !string.IsNullOrWhiteSpace(modelOverride) ? modelOverride.Trim() : baseConfig.Model;
        var effectiveKey = isUnsavedKeyOverride ? apiKeyOverride!.Trim() : baseConfig.ApiKey;
        var isConfigured = !string.IsNullOrWhiteSpace(effectiveKey) &&
                           !string.IsNullOrWhiteSpace(effectiveModel) &&
                           Uri.TryCreate(baseConfig.BaseUrl, UriKind.Absolute, out _);

        var testConfig = baseConfig with
        {
            Model = effectiveModel,
            ApiKey = effectiveKey,
            IsConfigured = isConfigured,
            DiagnosticMessage = string.IsNullOrWhiteSpace(effectiveKey)
                ? "API key is not configured."
                : (string.IsNullOrWhiteSpace(effectiveModel) ? "Model identifier is not configured." : null)
        };

        return (effective, baseConfig, testConfig, isUnsavedKeyOverride);
    }
}
