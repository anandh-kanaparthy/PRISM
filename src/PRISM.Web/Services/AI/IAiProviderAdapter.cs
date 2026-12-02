using System.Net;
using PRISM.Web.Options;

namespace PRISM.Web.Services.AI;

public record ProviderCompletionRequest(
    EffectiveProviderConfig Config,
    string SystemPrompt,
    string UserPrompt,
    int TimeoutSeconds,
    int MaxRetries,
    int MaxOutputTokens = 1024);

public record ProviderCompletionResponse(
    bool Success,
    string Content,
    string? ErrorReason);

public interface IAiProviderAdapter
{
    AiProviderKind ProviderKind { get; }
    string DisplayName { get; }

    Task<ProviderCompletionResponse> CompleteAsync(
        ProviderCompletionRequest request,
        CancellationToken cancellationToken = default);

    Task<ProviderConnectivityResult> TestConnectivityAsync(
        EffectiveProviderConfig config,
        int timeoutSeconds,
        CancellationToken cancellationToken = default);
}

public static class TransientRetryExecutor
{
    public static bool IsTransientStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    public static async Task<HttpResponseMessage> SendWithBoundedRetriesAsync(
        HttpClient httpClient,
        Func<HttpRequestMessage> requestFactory,
        int timeoutSeconds,
        int maxRetries,
        CancellationToken cancellationToken)
    {
        var attempts = 1 + Math.Clamp(maxRetries, 0, 3);
        Exception? lastException = null;

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 120)));

            try
            {
                using var request = requestFactory();
                var response = await httpClient.SendAsync(request, timeoutCts.Token);

                if (response.IsSuccessStatusCode ||
                    !IsTransientStatusCode(response.StatusCode) ||
                    attempt == attempts - 1)
                {
                    return response;
                }

                response.Dispose();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastException = new TimeoutException("Provider request timed out.");
                if (attempt == attempts - 1)
                {
                    throw lastException;
                }
            }
            catch (HttpRequestException ex)
            {
                lastException = ex;
                if (attempt == attempts - 1)
                {
                    throw;
                }
            }

            var delayMs = (int)(300 * Math.Pow(2, attempt));
            await Task.Delay(delayMs, cancellationToken);
        }

        throw lastException ?? new HttpRequestException("Provider request failed.");
    }
}
