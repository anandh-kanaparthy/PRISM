using System.Diagnostics;
using System.Net;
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

            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogWarning("Gemini request failed with HTTP {StatusCode} for model {Model}.", (int)response.StatusCode, request.Config.Model);
                return new ProviderCompletionResponse(
                    false,
                    string.Empty,
                    BuildDetailedGeminiError(response.StatusCode, responseBody, request.Config.Model));
            }

            var (text, blockReason, finishReason) = ExtractGeminiText(responseBody);
            if (!string.IsNullOrWhiteSpace(blockReason) && string.IsNullOrWhiteSpace(text))
            {
                _logger?.LogWarning("Gemini response blocked ({Reason}) for model {Model}.", blockReason, request.Config.Model);
                return new ProviderCompletionResponse(false, string.Empty, $"Google Gemini could not generate output ({blockReason}).");
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                var detail = string.IsNullOrWhiteSpace(finishReason)
                    ? "Google Gemini returned an empty or malformed response."
                    : $"Google Gemini returned no output text (finishReason: {finishReason}).";
                _logger?.LogWarning("Gemini returned empty text for model {Model} (finishReason={FinishReason}).", request.Config.Model, finishReason);
                return new ProviderCompletionResponse(false, string.Empty, detail);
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
            return new ProviderCompletionResponse(false, string.Empty, "Google Gemini service is unreachable due to a network error.");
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
        // Use 256 output tokens so Gemini 2.5 reasoning models do not exhaust token budget before emitting text
        var result = await CompleteAsync(
            new ProviderCompletionRequest(
                config,
                "Reply concisely in plain text.",
                "Reply with OK.",
                Math.Min(timeoutSeconds, 20),
                MaxRetries: 0,
                MaxOutputTokens: 256),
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

    private static string BuildDetailedGeminiError(HttpStatusCode statusCode, string responseBody, string model)
    {
        var (apiMessage, errorReason) = TryExtractGoogleError(responseBody);

        return statusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                string.Equals(errorReason, "ACCESS_TOKEN_TYPE_UNSUPPORTED", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(errorReason, "API_KEY_INVALID", StringComparison.OrdinalIgnoreCase)
                    ? $"Google Gemini rejected the API key (HTTP {(int)statusCode}: {errorReason}). Enter a valid Google AI Studio API key (starts with 'AIza...') in Settings."
                    : $"Google Gemini authentication/permission failed (HTTP {(int)statusCode}){(string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $": {apiMessage}")}",
            HttpStatusCode.BadRequest =>
                $"Google Gemini rejected the request or model '{model}' (HTTP 400){(string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $": {apiMessage}")}",
            HttpStatusCode.NotFound =>
                $"Google Gemini model '{model}' was not found on the configured API version (HTTP 404). Verify the model ID in Settings.",
            HttpStatusCode.TooManyRequests =>
                "Google Gemini rate limit or quota exceeded (HTTP 429). Please wait and retry or verify your quota.",
            HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable =>
                $"Google Gemini server error (HTTP {(int)statusCode}). Please retry shortly.",
            _ =>
                $"Google Gemini returned HTTP {(int)statusCode}{(string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $": {apiMessage}")}"
        };
    }

    private static (string? Message, string? Reason) TryExtractGoogleError(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return (null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (!doc.RootElement.TryGetProperty("error", out var errorObj))
            {
                return (null, null);
            }

            string? message = errorObj.TryGetProperty("message", out var msgElem) && msgElem.ValueKind == JsonValueKind.String
                ? msgElem.GetString()
                : null;

            string? reason = null;
            if (errorObj.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (detail.TryGetProperty("reason", out var reasonElem) && reasonElem.ValueKind == JsonValueKind.String)
                    {
                        reason = reasonElem.GetString();
                        if (!string.IsNullOrWhiteSpace(reason)) break;
                    }
                }
            }

            return (message, reason);
        }
        catch
        {
            return (null, null);
        }
    }

    private static (string? Text, string? BlockReason, string? FinishReason) ExtractGeminiText(string json)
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
            return (null, blockReason, null);
        }

        var first = candidates[0];
        string? finishReason = first.TryGetProperty("finishReason", out var fr) && fr.ValueKind == JsonValueKind.String
            ? fr.GetString()
            : null;

        if (!first.TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array)
        {
            return (null, blockReason, finishReason);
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
        return string.IsNullOrWhiteSpace(combined)
            ? (null, blockReason, finishReason)
            : (combined, blockReason, finishReason);
    }
}
