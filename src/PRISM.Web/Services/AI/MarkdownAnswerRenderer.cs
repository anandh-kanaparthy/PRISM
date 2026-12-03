using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;

namespace PRISM.Web.Services.AI;

/// <summary>
/// Renders PRISM answers from Markdown into a strict, XSS-safe allowlisted HTML subset
/// with clickable [Source N] links anchored to each answer's retrieved source cards.
/// </summary>
public static partial class MarkdownAnswerRenderer
{
    public static IHtmlContent Render(
        string? content,
        int answerId,
        IReadOnlyList<QuerySourceDto> sources)
        => new HtmlString(RenderToHtmlString(content, answerId, sources));

    public static string RenderToHtmlString(
        string? content,
        int answerId,
        IReadOnlyList<QuerySourceDto> sources)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return string.Empty;
        }

        var sourceLookup = sources
            .GroupBy(s => s.SourceNumber)
            .ToDictionary(g => g.Key, g => g.First());

        var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var sb = new StringBuilder();
        var i = 0;

        while (i < lines.Length)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.Trim();

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                i++;
                continue;
            }

            // 1. Fenced code block (```lang ... ```)
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var lang = trimmed[3..].Trim();
                var codeLines = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }

                if (i < lines.Length && lines[i].Trim().StartsWith("```", StringComparison.Ordinal))
                {
                    i++;
                }

                var langClass = SafeIdentifierRegex().IsMatch(lang)
                    ? $" class=\"language-{WebUtility.HtmlEncode(lang)}\""
                    : string.Empty;
                sb.Append("<pre class=\"prism-md-pre\"><code")
                  .Append(langClass)
                  .Append('>')
                  .Append(WebUtility.HtmlEncode(string.Join('\n', codeLines)))
                  .Append("</code></pre>");
                continue;
            }

            // 2. ATX Headings (# .. ######)
            var headingMatch = HeadingLineRegex().Match(rawLine);
            if (headingMatch.Success)
            {
                var level = headingMatch.Groups[1].Value.Length;
                var tag = level switch
                {
                    1 => "h3",
                    2 => "h4",
                    _ => "h5"
                };
                sb.Append('<').Append(tag).Append(" class=\"prism-md-heading\">")
                  .Append(RenderInline(headingMatch.Groups[2].Value, answerId, sourceLookup))
                  .Append("</").Append(tag).Append('>');
                i++;
                continue;
            }

            // 3. Horizontal rule
            if (HorizontalRuleRegex().IsMatch(rawLine))
            {
                sb.Append("<hr class=\"prism-md-hr\" />");
                i++;
                continue;
            }

            // 4. Markdown table
            if (i + 1 < lines.Length &&
                trimmed.Contains('|') &&
                TableSeparatorRegex().IsMatch(lines[i + 1]))
            {
                var headerCells = SplitTableRow(lines[i]);
                i += 2; // Skip header and separator

                sb.Append("<div class=\"table-responsive prism-md-table-wrap\"><table class=\"table table-sm table-bordered prism-md-table mb-0\"><thead><tr>");
                foreach (var cell in headerCells)
                {
                    sb.Append("<th>")
                      .Append(RenderInline(cell, answerId, sourceLookup))
                      .Append("</th>");
                }
                sb.Append("</tr></thead><tbody>");

                while (i < lines.Length)
                {
                    var rowTrimmed = lines[i].Trim();
                    if (string.IsNullOrWhiteSpace(rowTrimmed) || !rowTrimmed.Contains('|'))
                    {
                        break;
                    }

                    var cells = SplitTableRow(lines[i]);
                    sb.Append("<tr>");
                    for (var c = 0; c < headerCells.Count; c++)
                    {
                        var val = c < cells.Count ? cells[c] : string.Empty;
                        sb.Append("<td>")
                          .Append(RenderInline(val, answerId, sourceLookup))
                          .Append("</td>");
                    }
                    sb.Append("</tr>");
                    i++;
                }

                sb.Append("</tbody></table></div>");
                continue;
            }

            // 5. Blockquote (> ...)
            if (BlockquoteRegex().IsMatch(rawLine))
            {
                var quoteLines = new List<string>();
                while (i < lines.Length)
                {
                    var qMatch = BlockquoteRegex().Match(lines[i]);
                    if (!qMatch.Success)
                    {
                        break;
                    }
                    quoteLines.Add(qMatch.Groups[1].Value);
                    i++;
                }

                sb.Append("<blockquote class=\"prism-md-quote\"><p class=\"prism-md-p\">")
                  .Append(string.Join("<br />", quoteLines.Select(l => RenderInline(l, answerId, sourceLookup))))
                  .Append("</p></blockquote>");
                continue;
            }

            // 6. Unordered or Ordered list
            var ulMatch = UnorderedListRegex().Match(rawLine);
            var olMatch = OrderedListRegex().Match(rawLine);
            if (ulMatch.Success || olMatch.Success)
            {
                var isOrdered = olMatch.Success;
                var listTag = isOrdered ? "ol" : "ul";
                sb.Append('<').Append(listTag).Append(" class=\"prism-md-list\">");

                while (i < lines.Length)
                {
                    var itemMatch = isOrdered
                        ? OrderedListRegex().Match(lines[i])
                        : UnorderedListRegex().Match(lines[i]);

                    if (!itemMatch.Success)
                    {
                        break;
                    }

                    var itemContent = new StringBuilder(itemMatch.Groups[1].Value);
                    i++;

                    // Collect indented or wrapped continuation lines within the same list item
                    while (i < lines.Length &&
                           !string.IsNullOrWhiteSpace(lines[i]) &&
                           !IsBlockBoundary(lines, i))
                    {
                        itemContent.Append(' ').Append(lines[i].Trim());
                        i++;
                    }

                    sb.Append("<li>")
                      .Append(RenderInline(itemContent.ToString(), answerId, sourceLookup))
                      .Append("</li>");
                }

                sb.Append("</").Append(listTag).Append('>');
                continue;
            }

            // 7. Paragraph block
            var paraLines = new List<string> { rawLine.TrimEnd() };
            i++;
            while (i < lines.Length &&
                   !string.IsNullOrWhiteSpace(lines[i]) &&
                   !IsBlockBoundary(lines, i))
            {
                paraLines.Add(lines[i].TrimEnd());
                i++;
            }

            sb.Append("<p class=\"prism-md-p\">")
              .Append(string.Join("<br />", paraLines.Select(l => RenderInline(l, answerId, sourceLookup))))
              .Append("</p>");
        }

        return sb.ToString();
    }

    private static bool IsBlockBoundary(string[] lines, int index)
    {
        var line = lines[index];
        var trimmed = line.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal) ||
            HeadingLineRegex().IsMatch(line) ||
            HorizontalRuleRegex().IsMatch(line) ||
            BlockquoteRegex().IsMatch(line) ||
            UnorderedListRegex().IsMatch(line) ||
            OrderedListRegex().IsMatch(line))
        {
            return true;
        }

        return index + 1 < lines.Length &&
               trimmed.Contains('|') &&
               TableSeparatorRegex().IsMatch(lines[index + 1]);
    }

    private static List<string> SplitTableRow(string line)
    {
        var working = line.Trim();
        if (working.StartsWith('|')) working = working[1..];
        if (working.EndsWith('|')) working = working[..^1];
        return working.Split('|').Select(c => c.Trim()).ToList();
    }

    private static string RenderInline(
        string text,
        int answerId,
        IReadOnlyDictionary<int, QuerySourceDto> sourceLookup)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        // Normalize grouped citations like [Source 1, Source 2] -> [Source 1] [Source 2]
        var normalized = MultiSourceInlineRegex().Replace(text, match =>
        {
            var nums = DigitRegex().Matches(match.Groups[1].Value).Select(m => m.Value).ToList();
            return nums.Count > 0 ? string.Join(" ", nums.Select(n => $"[Source {n}]")) : match.Value;
        });

        // Process inline backtick code spans first so code content stays literal
        var sb = new StringBuilder();
        var lastIndex = 0;
        foreach (Match codeMatch in InlineCodeRegex().Matches(normalized))
        {
            if (codeMatch.Index > lastIndex)
            {
                sb.Append(RenderInlineRichSegment(normalized[lastIndex..codeMatch.Index], answerId, sourceLookup));
            }

            sb.Append("<code class=\"prism-md-code\">")
              .Append(WebUtility.HtmlEncode(codeMatch.Groups[1].Value))
              .Append("</code>");
            lastIndex = codeMatch.Index + codeMatch.Length;
        }

        if (lastIndex < normalized.Length)
        {
            sb.Append(RenderInlineRichSegment(normalized[lastIndex..], answerId, sourceLookup));
        }

        return sb.ToString();
    }

    private static string RenderInlineRichSegment(
        string segment,
        int answerId,
        IReadOnlyDictionary<int, QuerySourceDto> sourceLookup)
    {
        if (string.IsNullOrEmpty(segment))
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        var idx = 0;

        foreach (Match m in InlineTokenRegex().Matches(segment))
        {
            if (m.Index < idx)
            {
                continue;
            }

            if (m.Index > idx)
            {
                sb.Append(WebUtility.HtmlEncode(segment[idx..m.Index]));
            }

            if (m.Groups["sourceNum"].Success && int.TryParse(m.Groups["sourceNum"].Value, out var sourceNum))
            {
                sb.Append(RenderCitationBadge(sourceNum, answerId, sourceLookup));
            }
            else if (m.Groups["unverified"].Success)
            {
                sb.Append("<span class=\"prism-inline-citation prism-inline-citation-unverified\" title=\"Flagged by citation validator\">[Unverified Source]</span>");
            }
            else if (m.Groups["linkLabel"].Success)
            {
                var label = m.Groups["linkLabel"].Value;
                var url = m.Groups["linkUrl"].Value.Trim();
                if (IsSafeHttpUrl(url))
                {
                    sb.Append("<a href=\"")
                      .Append(WebUtility.HtmlEncode(url))
                      .Append("\" target=\"_blank\" rel=\"noopener noreferrer\" class=\"prism-md-link\">")
                      .Append(RenderInlineRichSegment(label, answerId, sourceLookup))
                      .Append("</a>");
                }
                else
                {
                    sb.Append(RenderInlineRichSegment(label, answerId, sourceLookup));
                }
            }
            else if (m.Groups["boldItalic"].Success)
            {
                sb.Append("<strong><em>")
                  .Append(RenderInlineRichSegment(m.Groups["boldItalic"].Value, answerId, sourceLookup))
                  .Append("</em></strong>");
            }
            else if (m.Groups["bold"].Success)
            {
                sb.Append("<strong>")
                  .Append(RenderInlineRichSegment(m.Groups["bold"].Value, answerId, sourceLookup))
                  .Append("</strong>");
            }
            else if (m.Groups["italic"].Success)
            {
                sb.Append("<em>")
                  .Append(RenderInlineRichSegment(m.Groups["italic"].Value, answerId, sourceLookup))
                  .Append("</em>");
            }
            else
            {
                sb.Append(WebUtility.HtmlEncode(m.Value));
            }

            idx = m.Index + m.Length;
        }

        if (idx < segment.Length)
        {
            sb.Append(WebUtility.HtmlEncode(segment[idx..]));
        }

        return sb.ToString();
    }

    private static string RenderCitationBadge(
        int sourceNum,
        int answerId,
        IReadOnlyDictionary<int, QuerySourceDto> sourceLookup)
    {
        if (sourceLookup.TryGetValue(sourceNum, out var src))
        {
            var location = src.PageNumber.HasValue
                ? $"Page {src.PageNumber.Value}, Passage #{src.ChunkIndex + 1}"
                : $"Passage #{src.ChunkIndex + 1}";
            var title = WebUtility.HtmlEncode($"Jump to Source {sourceNum}: {src.DocumentName} ({location})");

            return $"<a href=\"#answer-{answerId}-source-{sourceNum}\" class=\"prism-inline-citation\" data-source-number=\"{sourceNum}\" title=\"{title}\">[Source {sourceNum}]</a>";
        }

        return $"<span class=\"prism-inline-citation prism-inline-citation-unverified\" title=\"Source {sourceNum} is unavailable\">[Source {sourceNum}]</span>";
    }

    private static bool IsSafeHttpUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
           (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"^\s{0,3}(#{1,6})\s+(.+?)\s*#*\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingLineRegex();

    [GeneratedRegex(@"^\s{0,3}(?:---+|\*\*\*+|___+)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex HorizontalRuleRegex();

    [GeneratedRegex(@"^\s*\|?\s*:?-{2,}:?\s*(?:\|\s*:?-{2,}:?\s*)+\|?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TableSeparatorRegex();

    [GeneratedRegex(@"^\s{0,3}>\s?(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex BlockquoteRegex();

    [GeneratedRegex(@"^\s{0,3}[-*+]\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex UnorderedListRegex();

    [GeneratedRegex(@"^\s{0,3}\d+[\.\)]\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex OrderedListRegex();

    [GeneratedRegex(@"^[a-zA-Z0-9_+\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeIdentifierRegex();

    [GeneratedRegex(@"`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex InlineCodeRegex();

    [GeneratedRegex(@"\[Sources?\s+(\d+(?:\s*,\s*(?:Source\s+)?\d+)+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MultiSourceInlineRegex();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DigitRegex();

    [GeneratedRegex(
        @"\[Source\s+(?<sourceNum>\d+)\]" +
        @"|(?<unverified>\[Unverified\s+Source\])" +
        @"|\[(?<linkLabel>[^\]\n]+)\]\((?<linkUrl>[^\s\)\n]+)\)" +
        @"|\*\*\*(?<boldItalic>[^\*\n]+?)\*\*\*" +
        @"|\*\*(?<bold>.+?)\*\*" +
        @"|__(?<bold>.+?)__" +
        @"|(?<!\*)\*(?<italic>[^\*\n]+?)\*(?!\*)" +
        @"|(?<![A-Za-z0-9_])_(?<italic>[^_\n]+?)_(?![A-Za-z0-9_])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineTokenRegex();
}
