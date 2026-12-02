using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PRISM.Web.Data;
using PRISM.Web.Models;

namespace PRISM.Web.Services.Search;

public record SnippetSegment(string Text, bool IsHighlighted);

public record SearchHit(
    int ChunkId,
    int DocumentId,
    string DocumentName,
    string FileExtension,
    int ChunkIndex,
    int? PageNumber,
    double Score,
    string FullContent,
    IReadOnlyList<SnippetSegment> SnippetSegments,
    IReadOnlyList<string> MatchedTerms);

public record SearchResponse(
    string Query,
    int TotalIndexedChunks,
    IReadOnlyList<SearchHit> Hits);

/// <summary>
/// Optional extension point for hybrid/semantic reranking of BM25 candidate hits.
/// Default implementation preserves BM25 lexical ordering without external models.
/// </summary>
public interface ISearchReranker
{
    bool IsSemanticRerankingEnabled { get; }
    Task<IReadOnlyList<SearchHit>> RerankAsync(
        string query,
        IReadOnlyList<SearchHit> candidates,
        CancellationToken cancellationToken = default);
}

public sealed class LexicalOnlySearchReranker : ISearchReranker
{
    public bool IsSemanticRerankingEnabled => false;

    public Task<IReadOnlyList<SearchHit>> RerankAsync(
        string query,
        IReadOnlyList<SearchHit> candidates,
        CancellationToken cancellationToken = default)
        => Task.FromResult(candidates);
}

public interface IKnowledgeSearchService
{
    Task<SearchResponse> SearchAsync(
        string query,
        int maxResults = 20,
        CancellationToken cancellationToken = default,
        string? fileExtensionFilter = null,
        int? documentIdFilter = null);
}

public class Bm25SearchService : IKnowledgeSearchService
{
    private const double K1 = 1.5;
    private const double B = 0.75;

    private readonly PrismDbContext _db;
    private readonly ISearchReranker _reranker;

    public Bm25SearchService(PrismDbContext db, ISearchReranker? reranker = null)
    {
        _db = db;
        _reranker = reranker ?? new LexicalOnlySearchReranker();
    }

    public async Task<SearchResponse> SearchAsync(
        string query,
        int maxResults = 20,
        CancellationToken cancellationToken = default,
        string? fileExtensionFilter = null,
        int? documentIdFilter = null)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            var count = await _db.DocumentChunks.CountAsync(cancellationToken);
            return new SearchResponse(string.Empty, count, Array.Empty<SearchHit>());
        }

        var queryTokens = TextTokenizer.Tokenize(query, removeStopWords: true);
        var distinctQueryTerms = queryTokens.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var normalizedPhrase = TextTokenizer.NormalizeText(query);

        var chunkQuery = _db.DocumentChunks
            .AsNoTracking()
            .Where(c => c.Document.ProcessingStatus == ProcessingStatus.Processed);

        if (!string.IsNullOrWhiteSpace(fileExtensionFilter))
        {
            var ext = fileExtensionFilter.Trim();
            if (!ext.StartsWith('.')) ext = "." + ext;
            chunkQuery = chunkQuery.Where(c => c.Document.FileExtension == ext.ToLower());
        }

        if (documentIdFilter.HasValue)
        {
            chunkQuery = chunkQuery.Where(c => c.DocumentId == documentIdFilter.Value);
        }

        var chunks = await chunkQuery
            .Select(c => new ChunkIndexRecord(
                c.Id,
                c.DocumentId,
                c.Document.OriginalFileName,
                c.Document.FileExtension,
                c.ChunkIndex,
                c.PageNumber,
                c.Content))
            .ToListAsync(cancellationToken);

        if (chunks.Count == 0 || distinctQueryTerms.Count == 0)
        {
            return new SearchResponse(query.Trim(), chunks.Count, Array.Empty<SearchHit>());
        }

        // Tokenize corpus chunks once per search request
        var tokenizedCorpus = new List<(ChunkIndexRecord Chunk, Dictionary<string, int> TermFreqs, int Length, string NormalizedContent)>(chunks.Count);
        var documentFrequency = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        long totalLength = 0;

        foreach (var chunk in chunks)
        {
            var tokens = TextTokenizer.Tokenize(chunk.Content, removeStopWords: true);
            var tf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in tokens)
            {
                tf[token] = tf.GetValueOrDefault(token) + 1;
            }

            foreach (var term in tf.Keys)
            {
                if (distinctQueryTerms.Contains(term, StringComparer.OrdinalIgnoreCase))
                {
                    documentFrequency[term] = documentFrequency.GetValueOrDefault(term) + 1;
                }
            }

            totalLength += Math.Max(1, tokens.Count);
            tokenizedCorpus.Add((chunk, tf, Math.Max(1, tokens.Count), TextTokenizer.NormalizeText(chunk.Content)));
        }

        var n = tokenizedCorpus.Count;
        var avgDocLen = totalLength / (double)n;
        var scoredHits = new List<SearchHit>();

        foreach (var entry in tokenizedCorpus)
        {
            double score = 0;
            var matchedTerms = new List<string>();

            foreach (var term in distinctQueryTerms)
            {
                if (!entry.TermFreqs.TryGetValue(term, out var freq) || freq <= 0)
                {
                    continue;
                }

                matchedTerms.Add(term);
                var df = documentFrequency.GetValueOrDefault(term);
                var idf = Math.Log(1.0 + (n - df + 0.5) / (df + 0.5));
                var tfNorm = (freq * (K1 + 1.0)) /
                             (freq + K1 * (1.0 - B + B * (entry.Length / avgDocLen)));
                score += idf * tfNorm;
            }

            if (matchedTerms.Count == 0)
            {
                continue;
            }

            // Multi-term query coordination factor: favor passages matching a higher proportion of distinct query terms
            if (distinctQueryTerms.Count >= 2)
            {
                var coverage = matchedTerms.Count / (double)distinctQueryTerms.Count;
                score *= 0.5 + (0.7 * coverage);
            }

            // Phrase match boost when multi-word query appears contiguously
            if (distinctQueryTerms.Count >= 2 &&
                !string.IsNullOrWhiteSpace(normalizedPhrase) &&
                entry.NormalizedContent.Contains(normalizedPhrase, StringComparison.OrdinalIgnoreCase))
            {
                score += 2.0 * matchedTerms.Count;
            }

            // Small boost for matching terms in document filename
            var normalizedName = TextTokenizer.NormalizeText(entry.Chunk.OriginalFileName);
            var nameMatches = distinctQueryTerms.Count(t => normalizedName.Contains(t, StringComparison.OrdinalIgnoreCase));
            if (nameMatches > 0)
            {
                score += 0.35 * nameMatches;
            }

            var snippetSegments = BuildHighlightedSnippet(entry.Chunk.Content, matchedTerms);
            scoredHits.Add(new SearchHit(
                entry.Chunk.ChunkId,
                entry.Chunk.DocumentId,
                entry.Chunk.OriginalFileName,
                entry.Chunk.FileExtension,
                entry.Chunk.ChunkIndex,
                entry.Chunk.PageNumber,
                Math.Round(score, 4),
                entry.Chunk.Content,
                snippetSegments,
                matchedTerms));
        }

        var ordered = scoredHits
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.DocumentId)
            .ThenBy(h => h.ChunkIndex)
            .ToList();

        var ranked = SuppressNearDuplicates(ordered, Math.Clamp(maxResults, 1, 100));

        var finalHits = _reranker.IsSemanticRerankingEnabled && ranked.Count > 1
            ? await _reranker.RerankAsync(query.Trim(), ranked, cancellationToken)
            : ranked;

        return new SearchResponse(query.Trim(), chunks.Count, finalHits);
    }

    private static List<SearchHit> SuppressNearDuplicates(List<SearchHit> orderedHits, int maxResults)
    {
        if (orderedHits.Count <= 1)
        {
            return orderedHits.Take(maxResults).ToList();
        }

        var selected = new List<SearchHit>(Math.Min(maxResults, orderedHits.Count));
        var selectedTokenSetsByDoc = new Dictionary<int, List<HashSet<string>>>();

        foreach (var hit in orderedHits)
        {
            var tokenSet = TextTokenizer.Tokenize(hit.FullContent, removeStopWords: true)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var isNearDuplicate = false;
            if (selectedTokenSetsByDoc.TryGetValue(hit.DocumentId, out var existingSets))
            {
                foreach (var existing in existingSets)
                {
                    if (ComputeJaccardSimilarity(existing, tokenSet) >= 0.85)
                    {
                        isNearDuplicate = true;
                        break;
                    }
                }
            }

            if (isNearDuplicate)
            {
                continue;
            }

            selected.Add(hit);
            if (!selectedTokenSetsByDoc.TryGetValue(hit.DocumentId, out var list))
            {
                list = new List<HashSet<string>>();
                selectedTokenSetsByDoc[hit.DocumentId] = list;
            }
            list.Add(tokenSet);

            if (selected.Count >= maxResults)
            {
                break;
            }
        }

        return selected;
    }

    private static double ComputeJaccardSimilarity(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0)
        {
            return 0.0;
        }

        var intersection = 0;
        foreach (var item in a)
        {
            if (b.Contains(item))
            {
                intersection++;
            }
        }

        var union = a.Count + b.Count - intersection;
        return union == 0 ? 0.0 : intersection / (double)union;
    }

    public static IReadOnlyList<SnippetSegment> BuildHighlightedSnippet(
        string content,
        IReadOnlyCollection<string> terms,
        int maxSnippetLength = 360)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return Array.Empty<SnippetSegment>();
        }

        var excerpt = ExtractBestWindow(content, terms, maxSnippetLength);
        if (terms.Count == 0)
        {
            return new[] { new SnippetSegment(excerpt, false) };
        }

        var pattern = string.Join("|", terms
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t => t.Length)
            .Select(Regex.Escape));

        if (string.IsNullOrEmpty(pattern))
        {
            return new[] { new SnippetSegment(excerpt, false) };
        }

        var regex = new Regex(
            $@"\b({pattern})\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(250));
        var matches = regex.Matches(excerpt);
        if (matches.Count == 0)
        {
            return new[] { new SnippetSegment(excerpt, false) };
        }

        var segments = new List<SnippetSegment>();
        var cursor = 0;

        foreach (Match match in matches)
        {
            if (match.Index > cursor)
            {
                segments.Add(new SnippetSegment(excerpt[cursor..match.Index], false));
            }
            segments.Add(new SnippetSegment(match.Value, true));
            cursor = match.Index + match.Length;
        }

        if (cursor < excerpt.Length)
        {
            segments.Add(new SnippetSegment(excerpt[cursor..], false));
        }

        return segments;
    }

    private static string ExtractBestWindow(string content, IReadOnlyCollection<string> terms, int maxLength)
    {
        if (content.Length <= maxLength)
        {
            return content;
        }

        var firstMatchPos = -1;
        foreach (var term in terms)
        {
            var idx = content.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0 && (firstMatchPos == -1 || idx < firstMatchPos))
            {
                firstMatchPos = idx;
            }
        }

        var start = firstMatchPos > 80 ? firstMatchPos - 80 : 0;
        if (start > 0)
        {
            var spaceIdx = content.IndexOf(' ', start);
            if (spaceIdx > 0 && spaceIdx < start + 25)
            {
                start = spaceIdx + 1;
            }
        }

        var length = Math.Min(maxLength, content.Length - start);
        var slice = content.Substring(start, length);

        if (start + length < content.Length)
        {
            var lastSpace = slice.LastIndexOf(' ');
            if (lastSpace > maxLength / 2)
            {
                slice = slice[..lastSpace];
            }
            slice += "...";
        }

        if (start > 0)
        {
            slice = "..." + slice;
        }

        return slice;
    }

    private sealed record ChunkIndexRecord(
        int ChunkId,
        int DocumentId,
        string OriginalFileName,
        string FileExtension,
        int ChunkIndex,
        int? PageNumber,
        string Content);
}
