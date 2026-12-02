using System.Text.RegularExpressions;

namespace PRISM.Web.Services.Search;

public static partial class TextTokenizer
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "about", "an", "and", "are", "as", "at", "be", "been", "being", "but", "by",
        "can", "could", "describe", "did", "do", "does", "doing", "done", "explain", "for",
        "from", "give", "had", "has", "have", "having", "he", "her", "here", "hers", "him",
        "his", "how", "i", "if", "in", "into", "is", "it", "its", "itself", "just", "list",
        "me", "more", "most", "my", "no", "nor", "not", "of", "on", "once", "only", "or",
        "other", "our", "ours", "out", "over", "own", "please", "same", "she", "should",
        "so", "some", "such", "tell", "than", "that", "the", "their", "theirs", "them",
        "then", "there", "these", "they", "this", "those", "through", "to", "too", "under",
        "until", "up", "using", "very", "was", "we", "were", "what", "when", "where",
        "which", "while", "who", "whom", "why", "will", "with", "would", "you", "your",
        "yours"
    };

    public static string NormalizeText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var lower = input.ToLowerInvariant();
        var cleaned = NonAlphanumericRegex().Replace(lower, " ");
        return MultiSpaceRegex().Replace(cleaned, " ").Trim();
    }

    public static List<string> Tokenize(string? input, bool removeStopWords = true)
    {
        var normalized = NormalizeText(input);
        if (string.IsNullOrEmpty(normalized))
        {
            return new List<string>();
        }

        var rawTokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!removeStopWords)
        {
            return rawTokens.Where(t => t.Length > 1 || char.IsDigit(t[0])).ToList();
        }

        var filtered = rawTokens
            .Where(t => (t.Length > 1 || char.IsDigit(t[0])) && !StopWords.Contains(t))
            .ToList();

        // Fallback if query consisted entirely of stop words (e.g., "to be")
        if (filtered.Count == 0 && rawTokens.Length > 0)
        {
            return rawTokens.ToList();
        }

        return filtered;
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonAlphanumericRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}
