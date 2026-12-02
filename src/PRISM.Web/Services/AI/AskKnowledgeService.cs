using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PRISM.Web.Data;
using PRISM.Web.Models;
using PRISM.Web.Options;
using PRISM.Web.Services.Search;

namespace PRISM.Web.Services.AI;

public record AskQuestionResponse(
    bool Success,
    string? ErrorMessage,
    QueryHistoryDto? Entry);

public record QuerySourceDto(
    int SourceNumber,
    int? DocumentChunkId,
    int DocumentId,
    string DocumentName,
    int ChunkIndex,
    int? PageNumber,
    double RelevanceScore,
    string Excerpt,
    bool IsSourceAvailable);

public record QueryHistoryDto(
    int Id,
    string Question,
    string Answer,
    AnswerMode AnswerMode,
    string? ModelUsed,
    DateTime CreatedAt,
    IReadOnlyList<QuerySourceDto> Sources);

public interface IAskKnowledgeService
{
    Task<AskQuestionResponse> AskAsync(string question, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<QueryHistoryDto>> GetRecentHistoryAsync(int count = 20, CancellationToken cancellationToken = default);
    Task<bool> ClearHistoryAsync(CancellationToken cancellationToken = default);
}

public class AskKnowledgeService : IAskKnowledgeService
{
    private readonly PrismDbContext _db;
    private readonly IKnowledgeSearchService _searchService;
    private readonly IAnswerGenerationService _answerService;
    private readonly IAiSettingsStore? _settingsStore;
    private readonly AiProviderOptions _legacyOptions;

    public AskKnowledgeService(
        PrismDbContext db,
        IKnowledgeSearchService searchService,
        IAnswerGenerationService answerService,
        IOptions<AiProviderOptions> aiOptions,
        IAiSettingsStore? settingsStore = null)
    {
        _db = db;
        _searchService = searchService;
        _answerService = answerService;
        _legacyOptions = aiOptions.Value;
        _settingsStore = settingsStore;
    }

    public async Task<AskQuestionResponse> AskAsync(string question, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return new AskQuestionResponse(false, "Please enter a question to ask your knowledge base.", null);
        }

        var trimmedQuestion = question.Trim();
        if (trimmedQuestion.Length > 1500)
        {
            return new AskQuestionResponse(false, "Please keep your question under 1500 characters.", null);
        }

        var effectiveSettings = _settingsStore?.GetEffectiveSettings();
        var maxPassages = Math.Clamp(effectiveSettings?.MaxContextPassages ?? _legacyOptions.MaxContextPassages, 1, 10);
        var maxChars = effectiveSettings?.MaxContextCharacters ?? _legacyOptions.MaxContextCharacters;

        var searchResult = await _searchService.SearchAsync(trimmedQuestion, maxPassages, cancellationToken);

        var distinctQueryTerms = TextTokenizer.Tokenize(trimmedQuestion, removeStopWords: true)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Select bounded evidence once so synthesis, saved QuerySources, and UI citations match 1:1
        var boundedEvidence = SelectBoundedEvidence(searchResult.Hits, distinctQueryTerms, maxChars);

        var generation = await _answerService.GenerateAnswerAsync(
            trimmedQuestion,
            boundedEvidence,
            cancellationToken);

        var history = new QueryHistory
        {
            Question = trimmedQuestion,
            Answer = generation.Answer,
            AnswerMode = generation.Mode,
            ModelUsed = generation.ModelUsed,
            CreatedAt = DateTime.UtcNow
        };

        for (var i = 0; i < boundedEvidence.Count; i++)
        {
            var passage = boundedEvidence[i];
            var excerpt = BuildExcerpt(passage.Content);

            history.Sources.Add(new QuerySource
            {
                DocumentChunkId = passage.ChunkId,
                RelevanceScore = passage.RelevanceScore,
                Rank = i + 1,
                DocumentIdSnapshot = passage.DocumentId,
                DocumentNameSnapshot = passage.DocumentName,
                ChunkIndexSnapshot = passage.ChunkIndex,
                PageNumberSnapshot = passage.PageNumber,
                ExcerptSnapshot = excerpt
            });
        }

        _db.QueryHistories.Add(history);
        await _db.SaveChangesAsync(cancellationToken);

        var dto = new QueryHistoryDto(
            history.Id,
            history.Question,
            history.Answer,
            history.AnswerMode,
            history.ModelUsed,
            history.CreatedAt,
            boundedEvidence.Select(p => new QuerySourceDto(
                p.SourceNumber,
                p.ChunkId,
                p.DocumentId,
                p.DocumentName,
                p.ChunkIndex,
                p.PageNumber,
                p.RelevanceScore,
                BuildExcerpt(p.Content),
                IsSourceAvailable: true)).ToList());

        return new AskQuestionResponse(true, null, dto);
    }

    public async Task<IReadOnlyList<QueryHistoryDto>> GetRecentHistoryAsync(int count = 20, CancellationToken cancellationToken = default)
    {
        var items = await _db.QueryHistories
            .AsNoTracking()
            .OrderByDescending(q => q.CreatedAt)
            .Take(Math.Clamp(count, 1, 50))
            .Select(q => new
            {
                q.Id,
                q.Question,
                q.Answer,
                q.AnswerMode,
                q.ModelUsed,
                q.CreatedAt,
                Sources = q.Sources
                    .OrderBy(s => s.Rank)
                    .Select(s => new
                    {
                        s.Rank,
                        s.DocumentChunkId,
                        LiveDocumentId = s.DocumentChunk != null ? (int?)s.DocumentChunk.DocumentId : null,
                        LiveDocumentName = s.DocumentChunk != null ? s.DocumentChunk.Document.OriginalFileName : null,
                        LiveChunkIndex = s.DocumentChunk != null ? (int?)s.DocumentChunk.ChunkIndex : null,
                        LivePageNumber = s.DocumentChunk != null ? s.DocumentChunk.PageNumber : null,
                        LiveContent = s.DocumentChunk != null ? s.DocumentChunk.Content : null,
                        s.DocumentIdSnapshot,
                        s.DocumentNameSnapshot,
                        s.ChunkIndexSnapshot,
                        s.PageNumberSnapshot,
                        s.ExcerptSnapshot,
                        s.RelevanceScore
                    })
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        return items.Select(q => new QueryHistoryDto(
            q.Id,
            q.Question,
            q.Answer,
            q.AnswerMode,
            q.ModelUsed,
            q.CreatedAt,
            q.Sources.Select(s => new QuerySourceDto(
                s.Rank,
                s.DocumentChunkId,
                s.LiveDocumentId ?? s.DocumentIdSnapshot,
                !string.IsNullOrWhiteSpace(s.LiveDocumentName) ? s.LiveDocumentName : s.DocumentNameSnapshot,
                s.LiveChunkIndex ?? s.ChunkIndexSnapshot,
                s.LivePageNumber ?? s.PageNumberSnapshot,
                s.RelevanceScore,
                !string.IsNullOrWhiteSpace(s.LiveContent) ? BuildExcerpt(s.LiveContent) : s.ExcerptSnapshot,
                s.DocumentChunkId.HasValue && s.LiveDocumentId.HasValue)).ToList())).ToList();
    }

    public async Task<bool> ClearHistoryAsync(CancellationToken cancellationToken = default)
    {
        var all = await _db.QueryHistories.ToListAsync(cancellationToken);
        if (all.Count == 0)
        {
            return false;
        }

        _db.QueryHistories.RemoveRange(all);
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static List<RetrievedPassage> SelectBoundedEvidence(
        IReadOnlyList<SearchHit> hits,
        IReadOnlyList<string> queryTerms,
        int maxContextCharacters)
    {
        var selected = new List<RetrievedPassage>();
        if (hits.Count == 0)
        {
            return selected;
        }

        var topScore = hits[0].Score;

        // Avoid treating a single weak generic-word hit (e.g. "documents") on a multi-term absent question as valid evidence
        if (queryTerms.Count >= 4 && topScore < 0.65 && hits.All(h => h.MatchedTerms.Count <= 1))
        {
            return selected;
        }

        var minScoreThreshold = hits.Count > 1 && topScore > 1.5
            ? Math.Max(0.45, topScore * 0.35)
            : 0.0;

        var budget = Math.Max(1000, maxContextCharacters);
        var used = 0;

        for (var i = 0; i < hits.Count; i++)
        {
            var hit = hits[i];
            if (i > 0 && hit.Score < minScoreThreshold)
            {
                continue;
            }

            var approxBlockLength = hit.DocumentName.Length + hit.FullContent.Length + 64;
            if (used + approxBlockLength > budget && selected.Count > 0)
            {
                break;
            }

            selected.Add(new RetrievedPassage(
                selected.Count + 1,
                hit.ChunkId,
                hit.DocumentId,
                hit.DocumentName,
                hit.ChunkIndex,
                hit.PageNumber,
                hit.Score,
                hit.FullContent));
            used += approxBlockLength;
        }

        return selected;
    }

    private static string BuildExcerpt(string content, int maxLength = 420)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length <= maxLength)
        {
            return content;
        }

        var slice = content[..maxLength];
        var lastSpace = slice.LastIndexOf(' ');
        if (lastSpace > maxLength / 2)
        {
            slice = slice[..lastSpace];
        }
        return slice + "...";
    }
}
