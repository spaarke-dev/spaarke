using System.Net;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (shared with TSDR by task 503): the transport of one office's API. Each connector's client is a singleton,
/// so it is the serial queue of the environment's key for that office: one request at a time, never closer together than the configured
/// interval.
/// </summary>
/// <remarks>
/// <para>The key travels in the office's key header only. Redirects are not followed (the header would travel to the new host) and the HTTP
/// client factory's request logging is removed (the request line carries the office number): <c>RulesModule.Connectors.cs</c>. Failures are
/// answered with a code: no exception message, response body or header is logged or returned.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: no client of any patent or trademark office. (2) Extension: none.
/// (3) Cost of doing nothing: US events are not docketed automatically (FR-30), or each connector writes its own pacing and 429 reading.</para>
/// </remarks>
internal abstract class ConnectorClient : IDisposable
{
    /// <summary>Generic on purpose: no customer, project or person name leaves the environment.</summary>
    internal const string UserAgent = "docketing-connector/1.0";

    private readonly IHttpClientFactory _clients;
    private readonly TimeProvider _time;
    private readonly string _httpClientName;
    private readonly string _keyHeader;
    private readonly string _codePrefix;
    private readonly IReadOnlyCollection<HttpStatusCode> _noRecord;
    private readonly SemaphoreSlim _queue = new(1, 1);
    private long? _lastStarted;

    /// <param name="clients">The factory holding the connector's named client.</param>
    /// <param name="time">The clock.</param>
    /// <param name="httpClientName">The named client.</param>
    /// <param name="keyHeader">The header the office reads the key from.</param>
    /// <param name="codePrefix">The start of this connector's failure codes.</param>
    /// <param name="noRecord">The statuses that say the office holds no record for the number.</param>
    protected ConnectorClient(
        IHttpClientFactory clients, TimeProvider time, string httpClientName, string keyHeader, string codePrefix, params HttpStatusCode[] noRecord)
    {
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _httpClientName = httpClientName;
        _keyHeader = keyHeader;
        _codePrefix = codePrefix;
        _noRecord = noRecord;
    }

    /// <summary>One GET for JSON: <paramref name="path"/> below the client's base address, its body read by <paramref name="parse"/>.</summary>
    protected async Task<ConnectorFetch> GetAsync(
        string path, string apiKey, TimeSpan minInterval, Func<string, ConnectorFetch> parse, CancellationToken ct)
    {
        await _queue.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_lastStarted is { } last && minInterval - _time.GetElapsedTime(last) is var wait && wait > TimeSpan.Zero)
                await Task.Delay(wait, _time, ct).ConfigureAwait(false);
            _lastStarted = _time.GetTimestamp();

            using var client = _clients.CreateClient(_httpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.TryAddWithoutValidation(_keyHeader, apiKey);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");

            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            if (_noRecord.Contains(response.StatusCode))
                return ConnectorFetch.Of(ConnectorFetchState.NoRecord);

            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    return parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                case HttpStatusCode.TooManyRequests:
                    return ConnectorFetch.Of(ConnectorFetchState.RateLimited, retryAfter: RetryAfterOf(response));
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    return ConnectorFetch.Of(ConnectorFetchState.KeyRefused, _codePrefix + ".key_refused");
                default:
                    return ConnectorFetch.Of(ConnectorFetchState.Failed, $"{_codePrefix}.http_{(int)response.StatusCode}");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ConnectorFetch.Of(ConnectorFetchState.Failed, _codePrefix + ".timeout");
        }
        catch (HttpRequestException)
        {
            return ConnectorFetch.Of(ConnectorFetchState.Failed, _codePrefix + ".transport");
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
