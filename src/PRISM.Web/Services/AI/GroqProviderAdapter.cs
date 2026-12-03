using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PRISM.Web.Options;

namespace PRISM.Web.Services.AI;

public class GroqProviderAdapter : IAiProviderAdapter
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<GroqProviderAdapter>? _logger;

    public GroqProviderAdapter(HttpClient httpClient, ILogger<GroqProviderAdapter>? logger = null)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public AiProviderKind ProviderKind => AiProviderKind.Groq;
    public string DisplayName => "Groq";

    public async Task<ProviderCompletionResponse> CompleteAsync(
        ProviderCompletionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!request.Config.IsConfigured)
        {
            return new ProviderCompletionResponse(false, string.Empty, request.Config.DiagnosticMessage ?? "Groq is not configured.");
        }

        try
        {
            var endpoint = BuildChatCompletionsUri(request.Config.BaseUrl);
            var payload = JsonSerializer.Serialize(new
            {
                model = request.Config.Model,
                temperature = 0.2,
                max_tokens = request.MaxOutputTokens,
                messages = new[]
                {
                    new { role = "system", content = request.SystemPrompt },
                    new { role = "user", content = request.UserPrompt }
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
                    msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.Config.ApiKey);
                    return msg;
                },
                request.TimeoutSeconds,
                request.MaxRetries,
                cancellationToken);

            var json = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogWarning("Groq request failed with HTTP {StatusCode} for model {Model}.", (int)response.StatusCode, request.Config.Model);
                return new ProviderCompletionResponse(
                    false,
                    string.Empty,
                    BuildDetailedGroqError(response.StatusCode, json, request.Config.Model));
            }

            var (text, finishReason) = ExtractAssistantContent(json);
            if (string.IsNullOrWhiteSpace(text))
            {
                var detail = string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase)
                    ? "Groq returned no output text (finish_reason: length). The model may have exhausted its output token budget on reasoning."
                    : string.IsNullOrWhiteSpace(finishReason)
                        ? "Groq returned an empty or malformed response."
                        : $"Groq returned no output text (finish_reason: {finishReason}).";
                _logger?.LogWarning("Groq returned empty output for model {Model} (finish_reason={FinishReason}).", request.Config.Model, finishReason);
                return new ProviderCompletionResponse(false, string.Empty, detail);
            }

            return new ProviderCompletionResponse(true, text.Trim(), null);
        }
        catch (TimeoutException)
        {
            _logger?.LogWarning("Groq request timed out for model {Model}.", request.Config.Model);
            return new ProviderCompletionResponse(false, string.Empty, "Groq request timed out.");
        }
        catch (JsonException)
        {
            _logger?.LogWarning("Groq returned invalid JSON for model {Model}.", request.Config.Model);
            return new ProviderCompletionResponse(false, string.Empty, "Groq returned an invalid JSON response.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            _logger?.LogWarning("Groq request failed due to a network or transport error.");
            return new ProviderCompletionResponse(false, string.Empty, "Groq service is temporarily unreachable.");
        }
    }

    public async Task<ProviderConnectivityResult> TestConnectivityAsync(
        EffectiveProviderConfig config,
        int timeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        if (!config.IsConfigured)
        {
            return new ProviderConnectivityResult(false, DisplayName, config.Model, 0, config.DiagnosticMessage ?? "Groq API key is missing.");
        }

        var sw = Stopwatch.StartNew();
        // Use 512 tokens so reasoning-capable Groq models (e.g., openai/gpt-oss-20b) can finish reasoning and still emit text
        var result = await CompleteAsync(
            new ProviderCompletionRequest(
                config,
                "Reply concisely in plain text.",
                "Reply with OK.",
                Math.Clamp(timeoutSeconds, 10, 25),
                MaxRetries: 0,
                MaxOutputTokens: 512),
            cancellationToken);
        sw.Stop();

        return result.Success
            ? new ProviderConnectivityResult(true, DisplayName, config.Model, sw.ElapsedMilliseconds, $"Connected to Groq ({config.Model}) in {sw.ElapsedMilliseconds} ms.")
            : new ProviderConnectivityResult(false, DisplayName, config.Model, sw.ElapsedMilliseconds, result.ErrorReason ?? "Groq connection test failed.");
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

    private static (string? Text, string? FinishReason) ExtractAssistantContent(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            return (null, null);
        }

        var first = choices[0];
        string? finishReason = first.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String
            ? fr.GetString()
            : null;

        if (!first.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("content", out var content))
        {
            return (null, finishReason);
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return (content.GetString(), finishReason);
        }

        if (content.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in content.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object &&
                    part.TryGetProperty("text", out var textElem) &&
                    textElem.ValueKind == JsonValueKind.String)
                {
                    sb.Append(textElem.GetString());
                }
            }

            return (sb.Length > 0 ? sb.ToString() : null, finishReason);
        }

        return (null, finishReason);
    }

    private static string BuildDetailedGroqError(HttpStatusCode statusCode, string responseBody, string model)
    {
        var apiMessage = TryExtractGroqErrorMessage(responseBody);

        return statusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                $"Groq authentication failed (HTTP {(int)statusCode}){(string.IsNullOrWhiteSpace(apiMessage) ? ". Check the configured API key." : $": {apiMessage}")}",
            HttpStatusCode.BadRequest =>
                $"Groq rejected the request or model '{model}' (HTTP 400){(string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $": {apiMessage}")}",
            HttpStatusCode.NotFound =>
                $"Groq model '{model}' or endpoint was not found (HTTP 404){(string.IsNullOrWhiteSpace(apiMessage) ? ". Verify the selected model identifier." : $": {apiMessage}")}",
            HttpStatusCode.TooManyRequests =>
                "Groq rate limit or quota reached (HTTP 429). Please retry shortly.",
            _ =>
                $"Groq service returned HTTP {(int)statusCode}{(string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $": {apiMessage}")}"
        };
    }

    private static string? TryExtractGroqErrorMessage(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.TryGetProperty("error", out var errorObj) &&
                errorObj.TryGetProperty("message", out var msgElem) &&
                msgElem.ValueKind == JsonValueKind.String)
            {
                return msgElem.GetString();
            }
        }
        catch
        {
            // Ignore malformed error JSON and use HTTP status code fallback
        }

        return null;
    }

    internal static string MapHttpFailureReason(string provider, HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            $"{provider} authentication failed (HTTP {(int)statusCode}). Check the configured API key.",
        HttpStatusCode.TooManyRequests =>
            $"{provider} rate limit or quota reached (HTTP 429). Please retry shortly.",
        HttpStatusCode.NotFound =>
            $"{provider} model or endpoint was not found (HTTP 404). Verify the selected model identifier.",
        _ =>
            $"{provider} service returned HTTP {(int)statusCode}."
    };
}
