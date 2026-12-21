using System.Diagnostics;
using System.Net;

namespace ChatGPTWebSdk.Protocol;

/// <summary>Retry limits apply to idempotent GET requests only. Retry-After is a lower bound.</summary>
public sealed record ReadRetryOptions
{
    public int MaxRetries { get; init; } = 2;
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(10);
    internal void Validate()
    {
        if (MaxRetries is < 0 or > 6 || MaxDelay < TimeSpan.Zero || MaxDelay > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(ReadRetryOptions));
    }
}

internal static class NativeHttp
{
    internal static readonly ActivitySource Diagnostics = new("ChatGPTWebSdk");
    internal static readonly ReadRetryOptions Default = new();

    internal static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var hint = response.Headers.RetryAfter;
        var delay = hint?.Delta ?? hint?.Date - DateTimeOffset.UtcNow;
        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    internal static async Task<HttpResponseMessage> ReadAsync(HttpClient http, Func<HttpRequestMessage> create,
        ReadRetryOptions options, CancellationToken ct)
    {
        options.Validate();
        using var activity = Diagnostics.StartActivity("sdk.read");
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var request = create();
            if (request.Method != HttpMethod.Get || request.Content is not null)
                throw new InvalidOperationException("Only bodyless reads can be retried.");
            var delay = TimeSpan.FromMilliseconds(150 * (1 << attempt) + Random.Shared.Next(100));
            activity?.SetTag("sdk.retry_count", attempt);
            try
            {
                var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                activity?.SetTag("http.response.status_code", (int)response.StatusCode);
                if (attempt >= options.MaxRetries || response.Headers.Contains("cf-mitigated") ||
                    response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or
                        HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)) return response;
                delay = RetryAfter(response) ?? delay;
                if (delay > options.MaxDelay) return response;
                response.Dispose();
            }
            catch (HttpRequestException error) when (attempt < options.MaxRetries && delay <= options.MaxDelay &&
                error.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded)
            {
                // The previous GET has no effect to reconcile.
            }
            await Task.Delay(delay, ct).ConfigureAwait(false);
        }
    }
}
