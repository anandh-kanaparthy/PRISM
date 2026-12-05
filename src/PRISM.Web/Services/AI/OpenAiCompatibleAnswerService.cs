using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PRISM.Web.Models;
using PRISM.Web.Options;

namespace PRISM.Web.Services.AI;

public class OpenAiCompatibleAnswerService : IAnswerGenerationService
{
    private readonly HttpClient _httpClient;
    private readonly AiProviderOptions _options;
    private readonly ILogger<OpenAiCompatibleAnswerService>? _logger;

    public OpenAiCompatibleAnswerService(
        HttpClient httpClient,
        IOptions<AiProviderOptions> options,
        ILogger<OpenAiCompatibleAnswerService>? logger = null)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    public string? ConfiguredModelName => IsAiConfigured() ? _options.Model!.Trim() : null;
    public string? ActiveProviderName => IsAiConfigured() ? "OpenAI-Compatible" : null;
    public ProviderVerificationState ActiveProviderVerificationState => IsAiConfigured()
        ? ProviderVerificationState.ConfiguredUntested
        : ProviderVerificationState.NotConfigured;

    public bool IsAiConfigured()
    {
        if (!_options.Enabled)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_options.BaseUrl) ||
            string.IsNullOrWhiteSpace(_options.Model) ||
            string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return false;
        }

        if (!Uri.TryCreate(_options.BaseUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        var key = _options.ApiKey.Trim();
        if (key.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase) ||
            key.Contains("REPLACE_ME", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public async Task<AnswerGenerationResult> GenerateAnswerAsync(
        string question,
        IReadOnlyList<RetrievedPassage> passages,
        CancellationToken cancellationToken = default)
    {
        if (passages.Count == 0 || !IsAiConfigured())
        {
            return RetrievalOnlyAnswerBuilder.Build(question, passages);
        }

        try
        {
            var endpoint = BuildChatCompletionsUri(_options.BaseUrl!);
            var contextPrompt = BuildGroundedUserPrompt(question, passages, _options.MaxContextCharacters);

            var payload = new
            {
                model = _options.Model!.Trim(),
                temperature = 0.2,
                messages = new[]
                {
                    new
                    {
                        role = "system",
                        content =
                            "You are PRISM, a grounded personal knowledge assistant. " +
                            "Answer the user's question strictly using the provided source passages. " +
                            "Do not invent facts, numbers, document names, or citations. " +
                            "Cite sources inline using [Source N] matching the provided source numbers (1 to N). " +
                            "Clearly distinguish facts explicitly stated in the sources from any brief reasonable interpretation. " +
                            "If the provided sources do not contain enough information to answer the question, state that clearly."
                    },
                    new
                    {
                        role = "user",
                        content = contextPrompt
                    }
                }
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey!.Trim());

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 5, 120)));

            using var response = await _httpClient.SendAsync(request, timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogWarning("AI provider returned non-success status {StatusCode}", (int)response.StatusCode);

                var reason = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                        $"AI provider rejected credentials (HTTP {(int)response.StatusCode}); showing retrieval-only evidence",
                    HttpStatusCode.TooManyRequests =>
                        "AI provider rate limit reached (HTTP 429); showing retrieval-only evidence",
                    _ =>
                        $"AI provider returned HTTP {(int)response.StatusCode}; showing retrieval-only evidence"
                };

                return RetrievalOnlyAnswerBuilder.Build(question, passages, reason);
            }

            var json = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            var answerText = ExtractAssistantContent(json);

            if (string.IsNullOrWhiteSpace(answerText))
            {
                _logger?.LogWarning("AI provider returned empty or unrecognized completion payload.");
                return RetrievalOnlyAnswerBuilder.Build(
                    question,
                    passages,
                    "AI provider returned an empty or malformed response; showing retrieval-only evidence");
            }

            var citationCheck = CitationValidator.ValidateAndSanitize(answerText.Trim(), passages.Count);

            return new AnswerGenerationResult(
                citationCheck.ValidatedAnswer,
                AnswerMode.AiGenerated,
                _options.Model!.Trim(),
                null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning("AI provider request timed out after configured timeout.");
            return RetrievalOnlyAnswerBuilder.Build(
                question,
                passages,
                "AI provider request timed out; showing retrieval-only evidence");
        }
        catch (JsonException)
        {
            _logger?.LogWarning("AI provider returned invalid JSON response.");
            return RetrievalOnlyAnswerBuilder.Build(
                question,
                passages,
                "AI provider returned an invalid JSON response; showing retrieval-only evidence");
        }
        catch (Exception)
        {
            _logger?.LogWarning("AI provider request failed due to network or transport error.");
            return RetrievalOnlyAnswerBuilder.Build(
                question,
                passages,
                "AI provider was unreachable; showing retrieval-only evidence");
        }
    }

    public static string BuildGroundedUserPrompt(
        string question,
        IReadOnlyList<RetrievedPassage> passages,
        int maxContextCharacters)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Question:");
        sb.AppendLine(question.Trim());
        sb.AppendLine();
        sb.AppendLine("Retrieved Source Passages:");

        var budget = Math.Max(1000, maxContextCharacters);
        var used = 0;

        foreach (var p in passages)
        {
            var location = p.PageNumber.HasValue
                ? $"Page {p.PageNumber.Value}, Passage {p.ChunkIndex + 1}"
                : $"Passage {p.ChunkIndex + 1}";

            var block = $"[Source {p.SourceNumber}] Document: {p.DocumentName} ({location})\n{p.Content}\n\n";
            if (used + block.Length > budget && used > 0)
            {
                break;
            }

            sb.Append(block);
            used += block.Length;
        }

        sb.AppendLine("Provide a clear, concise, source-grounded answer citing [Source N].");
        return sb.ToString();
    }

    private static string BuildChatCompletionsUri(string baseUrl)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        return $"{trimmed}/chat/completions";
    }

    private static string? ExtractAssistantContent(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            return null;
        }

        var firstChoice = choices[0];
        if (!firstChoice.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return content.GetString();
    }
}
