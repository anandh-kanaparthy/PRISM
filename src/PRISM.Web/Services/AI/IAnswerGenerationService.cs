using PRISM.Web.Models;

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
    string? FallbackReason);

public interface IAnswerGenerationService
{
    bool IsAiConfigured();
    string? ConfiguredModelName { get; }
    Task<AnswerGenerationResult> GenerateAnswerAsync(
        string question,
        IReadOnlyList<RetrievedPassage> passages,
        CancellationToken cancellationToken = default);
}
