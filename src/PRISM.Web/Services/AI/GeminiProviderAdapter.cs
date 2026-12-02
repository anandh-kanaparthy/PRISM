using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PRISM.Web.Options;

namespace PRISM.Web.Services.AI;

public class GeminiProviderAdapter : IAiProviderAdapter
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<GeminiProviderAdapter>? _logger;

    public GeminiProviderAdapter(HttpClient httpClient, ILogger<GeminiProviderAdapter>? logger = null)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public AiProviderKind ProviderKind => AiProviderKind.Gemini;
    public string DisplayName => "Google Gemini";

    public async Task<ProviderCompletionResponse> CompleteAsync(
        ProviderCompletionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!request.Config.IsConfigured)
        {
            return new ProviderCompletionResponse(false, string.Empty, request.Config.DiagnosticMessage ?? "Google Gemini is not configured.");
        }

        try
        {
            var endpoint = BuildGenerateContentUri(request.Config.BaseUrl, request.Config.Model);
            var payload = JsonSerializer.Serialize(new
            {
                systemInstruction = new
                {
                    parts = new[]
                    {
                        new { text = request.SystemPrompt }
                    }
                },
                contents = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[]
                        {
                            new { text = request.UserPrompt }
                        }
                    }
                },
                generationConfig = new
                {
                    temperature = 0.2,
                    maxOutputTokens = request.MaxOutputTokens
                }
            });

            using var response = await TransientRetryExecutor.SendWithBoundedRetriesAsync(
                _httpClient,
                () =>
                {
                    var msg = new HttpRequestMessage(HttpMethod.Post, endpoint)
                    {
                        Content = new StringContent(payload, Encoding.UTF8, "application/json")
                    };
                    // Pass Gemini API key in header rather than URL query string so secrets never appear in logs
                    msg.Headers.Add("x-goog-api-key", request.Config.ApiKey);
                    return msg;
                },
                request.TimeoutSeconds,
                request.MaxRetries,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogWarning("Gemini request failed with HTTP {StatusCode} for model {Model}.", (int)response.StatusCode, request.Config.Model);
                return new ProviderCompletionResponse(false, string.Empty, GroqProviderAdapter.MapHttpFailureReason("Google Gemini", response.StatusCode));
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var (text, blockReason) = ExtractGeminiText(json);
            if (!string.IsNullOrWhiteSpace(blockReason) && string.IsNullOrWhiteSpace(text))
            {
                _logger?.LogWarning("Gemini response blocked ({Reason}) for model {Model}.", blockReason, request.Config.Model);
                return new ProviderCompletionResponse(false, string.Empty, $"Google Gemini could not generate output ({blockReason}).");
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                _logger?.LogWarning("Gemini returned an empty or unrecognized payload for model {Model}.", request.Config.Model);
                return new ProviderCompletionResponse(false, string.Empty, "Google Gemini returned an empty or malformed response.");
            }

            return new ProviderCompletionResponse(true, text.Trim(), null);
        }
        catch (TimeoutException)
        {
            _logger?.LogWarning("Gemini request timed out for model {Model}.", request.Config.Model);
            return new ProviderCompletionResponse(false, string.Empty, "Google Gemini request timed out.");
        }
        catch (JsonException)
        {
            _logger?.LogWarning("Gemini returned invalid JSON for model {Model}.", request.Config.Model);
            return new ProviderCompletionResponse(false, string.Empty, "Google Gemini returned an invalid JSON response.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            _logger?.LogWarning("Gemini request failed due to a network or transport error.");
            return new ProviderCompletionResponse(false, string.Empty, "Google Gemini service is temporarily unreachable.");
        }
    }

    public async Task<ProviderConnectivityResult> TestConnectivityAsync(
        EffectiveProviderConfig config,
        int timeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        if (!config.IsConfigured)
        {
            return new ProviderConnectivityResult(false, DisplayName, config.Model, 0, config.DiagnosticMessage ?? "Gemini API key is missing.");
        }

        var sw = Stopwatch.StartNew();
        var result = await CompleteAsync(
            new ProviderCompletionRequest(
                config,
                "Reply concisely.",
                "Reply with OK.",
                Math.Min(timeoutSeconds, 15),
                MaxRetries: 0,
                MaxOutputTokens: 16),
            cancellationToken);
        sw.Stop();

        return result.Success
            ? new ProviderConnectivityResult(true, DisplayName, config.Model, sw.ElapsedMilliseconds, $"Connected to Google Gemini ({config.Model}) in {sw.ElapsedMilliseconds} ms.")
            : new ProviderConnectivityResult(false, DisplayName, config.Model, sw.ElapsedMilliseconds, result.ErrorReason ?? "Google Gemini connection test failed.");
    }

    public static string BuildGenerateContentUri(string baseUrl, string model)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        var cleanModel = model.Trim();
        if (cleanModel.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
        {
            cleanModel = cleanModel["models/".Length..];
        }

        return $"{trimmed}/models/{Uri.EscapeDataString(cleanModel)}:generateContent";
    }

    private static (string? Text, string? BlockReason) ExtractGeminiText(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string? blockReason = null;
        if (root.TryGetProperty("promptFeedback", out var feedback) &&
            feedback.TryGetProperty("blockReason", out var br) &&
            br.ValueKind == JsonValueKind.String)
        {
            blockReason = br.GetString();
        }

        if (!root.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            return (null, blockReason);
        }

        var first = candidates[0];
        if (!first.TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array)
        {
            return (null, blockReason);
        }

        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var textElem) && textElem.ValueKind == JsonValueKind.String)
            {
                var segment = textElem.GetString();
                if (!string.IsNullOrEmpty(segment))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(segment);
                }
            }
        }

        var combined = sb.ToString();
        return string.IsNullOrWhiteSpace(combined) ? (null, blockReason) : (combined, blockReason);
    }
}
