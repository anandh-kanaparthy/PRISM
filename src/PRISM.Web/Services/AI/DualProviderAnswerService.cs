using PRISM.Web.Models;
using PRISM.Web.Options;

namespace PRISM.Web.Services.AI;

public class DualProviderAnswerService : IDualProviderAnswerService
{
    private readonly IAiSettingsStore _settingsStore;
    private readonly IReadOnlyDictionary<AiProviderKind, IAiProviderAdapter> _adapters;

    public DualProviderAnswerService(
        IAiSettingsStore settingsStore,
        IEnumerable<IAiProviderAdapter> adapters)
    {
        _settingsStore = settingsStore;
        _adapters = adapters.ToDictionary(a => a.ProviderKind);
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

        var response = await adapter.CompleteAsync(
            new ProviderCompletionRequest(
                providerConfig,
                GroundedPromptBuilder.SystemInstruction,
                userPrompt,
                effective.TimeoutSeconds,
                effective.MaxRetries,
                MaxOutputTokens: 1200),
            cancellationToken);

        if (!response.Success || string.IsNullOrWhiteSpace(response.Content))
        {
            var fallback = RetrievalOnlyAnswerBuilder.Build(
                question,
                passages,
                response.ErrorReason ?? $"{adapter.DisplayName} is temporarily unavailable");

            return fallback with { IsProviderFallback = true };
        }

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
    {
        var effective = _settingsStore.GetEffectiveSettings();
        var config = provider == AiProviderKind.Groq ? effective.Groq : effective.Gemini;

        if (!_adapters.TryGetValue(provider, out var adapter))
        {
            return Task.FromResult(new ProviderConnectivityResult(
                false,
                provider.ToString(),
                config.Model,
                0,
                $"Adapter for {provider} is unavailable."));
        }

        return adapter.TestConnectivityAsync(config, effective.TimeoutSeconds, cancellationToken);
    }
}
