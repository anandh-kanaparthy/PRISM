using PRISM.Web.Models;
using PRISM.Web.Options;

namespace PRISM.Web.Services.AI;

public record RetrievedPassage(
    int SourceNumber,
    int ChunkId,
    int DocumentId,
    string DocumentName,
    int ChunkIndex,
    int? PageNumber,
    double RelevanceScore,
    string Content);

public record AnswerGenerationResult(
    string Answer,
    AnswerMode Mode,
    string? ModelUsed,
    string? FallbackReason,
    string? ProviderName = null,
    bool IsProviderFallback = false);

public record ProviderConnectivityResult(
    bool Success,
    string ProviderName,
    string Model,
    long LatencyMs,
    string Message);

public interface IAnswerGenerationService
{
    bool IsAiConfigured();
    string? ConfiguredModelName { get; }
    string? ActiveProviderName { get; }
    ProviderVerificationState ActiveProviderVerificationState { get; }
    Task<AnswerGenerationResult> GenerateAnswerAsync(
        string question,
        IReadOnlyList<RetrievedPassage> passages,
        CancellationToken cancellationToken = default);
}

public interface IDualProviderAnswerService : IAnswerGenerationService
{
    Task<ProviderConnectivityResult> TestConnectivityAsync(
        AiProviderKind provider,
        CancellationToken cancellationToken = default);

    Task<ProviderConnectivityResult> TestConnectivityAsync(
        AiProviderKind provider,
        string? modelOverride,
        string? apiKeyOverride,
        CancellationToken cancellationToken = default);

    Task<ProviderConnectivityResult> TestSampleGenerationAsync(
        AiProviderKind provider,
        string? modelOverride,
        string? apiKeyOverride,
        CancellationToken cancellationToken = default);
}
