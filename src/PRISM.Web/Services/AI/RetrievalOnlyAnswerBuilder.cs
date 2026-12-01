using System.Text;
using System.Text.RegularExpressions;
using PRISM.Web.Models;
using PRISM.Web.Services.Search;

namespace PRISM.Web.Services.AI;

public static partial class RetrievalOnlyAnswerBuilder
{
    public static AnswerGenerationResult Build(
        string question,
        IReadOnlyList<RetrievedPassage> passages,
        string? fallbackReason = null)
    {
        if (passages.Count == 0)
        {
            var emptyMsg = new StringBuilder();
            emptyMsg.AppendLine("No matching passages were found in your indexed documents for this question.");
            emptyMsg.AppendLine();
            emptyMsg.Append("Try uploading relevant documents or rephrasing your question with key terms present in your files.");

            return new AnswerGenerationResult(
                emptyMsg.ToString(),
                AnswerMode.RetrievalOnly,
                null,
                fallbackReason);
        }

        var queryTerms = TextTokenizer.Tokenize(question, removeStopWords: true)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(fallbackReason))
        {
            sb.AppendLine($"Retrieval-only response ({fallbackReason}):");
        }
        else
        {
            sb.AppendLine("Retrieval-only evidence summary (AI synthesis is not configured):");
        }

        sb.AppendLine();
        sb.AppendLine($"Found {passages.Count} relevant passage(s) across your uploaded documents:");
        sb.AppendLine();

        foreach (var passage in passages)
        {
            var location = passage.PageNumber.HasValue
                ? $"Page {passage.PageNumber.Value}, Passage #{passage.ChunkIndex + 1}"
                : $"Passage #{passage.ChunkIndex + 1}";

            var keyExcerpt = ExtractTopRelevantSentences(passage.Content, queryTerms, maxLength: 340);
            sb.AppendLine($"[Source {passage.SourceNumber}] {passage.DocumentName} ({location})");
            sb.AppendLine(keyExcerpt);
            sb.AppendLine();
        }

        return new AnswerGenerationResult(
            sb.ToString().Trim(),
            AnswerMode.RetrievalOnly,
            null,
            fallbackReason);
    }

    private static string ExtractTopRelevantSentences(
        string content,
        IReadOnlyList<string> queryTerms,
        int maxLength)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return string.Empty;
        }

        var sentences = SentenceSplitRegex().Split(content.Trim())
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

        if (sentences.Count <= 2 || queryTerms.Count == 0)
        {
            return TruncateCleanly(content.Trim(), maxLength);
        }

        var scored = sentences
            .Select((sentence, idx) =>
            {
                var hits = queryTerms.Count(t =>
                    sentence.Contains(t, StringComparison.OrdinalIgnoreCase));
                return (Sentence: sentence, Index: idx, Hits: hits);
            })
            .OrderByDescending(x => x.Hits)
            .ThenBy(x => x.Index)
            .Take(2)
            .OrderBy(x => x.Index)
            .Select(x => x.Sentence);

        var joined = string.Join(" ", scored);
        return TruncateCleanly(joined, maxLength);
    }

    private static string TruncateCleanly(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        var slice = text[..maxLength];
        var lastSpace = slice.LastIndexOf(' ');
        if (lastSpace > maxLength / 2)
        {
            slice = slice[..lastSpace];
        }

        return slice + "...";
    }

    [GeneratedRegex(@"(?<=[\.\!\?])\s+")]
    private static partial Regex SentenceSplitRegex();
}
