using System.Net;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502: the one place that sends a request to the USPTO Open Data Portal. A singleton, so it is the serial queue of
/// the environment's key: one request at a time, never closer together than the configured interval.
/// </summary>
/// <remarks>
/// <para>The key travels in the <c>X-API-KEY</c> header only. Redirects are not followed (the header would travel to the new host) and the
/// HTTP client factory's request logging is removed (the request line carries the application number). Failures are answered with a code:
/// no exception message, response body or header is logged or returned.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: no client of any patent office. (2) Extension: none.
/// (3) Cost of doing nothing: US patent events are not docketed automatically (FR-30).</para>
/// </remarks>
internal sealed class OdpClient : IDisposable
{
    internal const string HttpClientName = "uspto-odp";
    internal const string BaseAddress = "https://api.uspto.gov/";

    /// <summary>Generic on purpose: no customer, project or person name leaves the environment.</summary>
    internal const string UserAgent = "docketing-connector/1.0";

    internal const string KeyHeader = "X-API-KEY";

    internal const string KeyRefusedCode = "odp.key_refused";
    internal const string TransportCode = "odp.transport";
    internal const string TimeoutCode = "odp.timeout";

    private readonly IHttpClientFactory _clients;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _queue = new(1, 1);
    private long? _lastStarted;

    public OdpClient(IHttpClientFactory clients, TimeProvider time)
    {
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>The transaction history of one application.</summary>
    internal async Task<ConnectorFetch> GetTransactionsAsync(string applicationNumber, string apiKey, TimeSpan minInterval, CancellationToken ct)
    {
        await _queue.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_lastStarted is { } last && minInterval - _time.GetElapsedTime(last) is var wait && wait > TimeSpan.Zero)
                await Task.Delay(wait, _time, ct).ConfigureAwait(false);
            _lastStarted = _time.GetTimestamp();

            using var client = _clients.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"api/v1/patent/applications/{Uri.EscapeDataString(applicationNumber)}/transactions");
            request.Headers.TryAddWithoutValidation(KeyHeader, apiKey);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");

            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    return OdpEventMapper.Parse(body, applicationNumber);
                case HttpStatusCode.NotFound:
                    return ConnectorFetch.Of(ConnectorFetchState.NoRecord);
                case HttpStatusCode.TooManyRequests:
                    return ConnectorFetch.Of(ConnectorFetchState.RateLimited, retryAfter: RetryAfterOf(response));
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    return ConnectorFetch.Of(ConnectorFetchState.KeyRefused, KeyRefusedCode);
                default:
                    return ConnectorFetch.Of(ConnectorFetchState.Failed, $"odp.http_{(int)response.StatusCode}");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ConnectorFetch.Of(ConnectorFetchState.Failed, TimeoutCode);
        }
        catch (HttpRequestException)
        {
            return ConnectorFetch.Of(ConnectorFetchState.Failed, TransportCode);
        }
        finally
        {
            _queue.Release();
        }
    }

    private TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        var wait = header?.Delta ?? (header?.Date is { } at ? at - _time.GetUtcNow() : null);
        return wait is { } value && value < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    public void Dispose() => _queue.Dispose();
}
