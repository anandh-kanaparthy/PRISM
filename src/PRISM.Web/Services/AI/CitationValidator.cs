using System.Text.RegularExpressions;

namespace PRISM.Web.Services.AI;

public record CitationValidationResult(
    string ValidatedAnswer,
    bool HadInvalidCitations,
    IReadOnlyList<int> InvalidSourceNumbers);

public static partial class CitationValidator
{
    public static CitationValidationResult ValidateAndSanitize(string answer, int availableSourceCount)
    {
        if (string.IsNullOrWhiteSpace(answer))
        {
            return new CitationValidationResult(string.Empty, false, Array.Empty<int>());
        }

        var normalized = MultiSourceCitationRegex().Replace(answer, match =>
        {
            var numbers = DigitRegex().Matches(match.Groups[1].Value)
                .Select(m => m.Value)
                .ToList();
            return numbers.Count > 0
                ? string.Join(" ", numbers.Select(n => $"[Source {n}]"))
                : match.Value;
        });

        var invalidNumbers = new List<int>();
        var sanitized = SourceCitationRegex().Replace(normalized, match =>
        {
            if (int.TryParse(match.Groups[1].Value, out var sourceNum) &&
                sourceNum >= 1 &&
                sourceNum <= availableSourceCount)
            {
                return match.Value;
            }

            if (int.TryParse(match.Groups[1].Value, out var badNum) && !invalidNumbers.Contains(badNum))
            {
                invalidNumbers.Add(badNum);
            }

            return "[Unverified Source]";
        });

        if (invalidNumbers.Count > 0)
        {
            sanitized = sanitized.TrimEnd() +
                        "\n\nNote: Citation validation flagged reference(s) outside the retrieved passage list.";
        }

        return new CitationValidationResult(sanitized, invalidNumbers.Count > 0, invalidNumbers);
    }

    [GeneratedRegex(@"\[Source\s+(\d+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SourceCitationRegex();

    [GeneratedRegex(@"\[Sources?\s+(\d+(?:\s*,\s*(?:Source\s+)?\d+)+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MultiSourceCitationRegex();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DigitRegex();
}
