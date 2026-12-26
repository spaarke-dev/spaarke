using System.Net;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;

/// <summary>
/// spaarke-rules-engine-r1 task 503: the one place that sends a request to USPTO TSDR (<see cref="ConnectorClient"/> has the queue, the pacing
/// and the answers).
/// </summary>
/// <remarks>Host, path, key header and statuses come from a third-party mirror of the office's specification; the task note lists what is still
/// to be confirmed against the live service.</remarks>
internal sealed class TsdrClient(IHttpClientFactory clients, TimeProvider time)
    : ConnectorClient(clients, time, HttpClientName, KeyHeader, TsdrPollerJob.Code, HttpStatusCode.NotFound, HttpStatusCode.NoContent)
{
    internal const string HttpClientName = "uspto-tsdr";
    internal const string BaseAddress = "https://tsdrapi.uspto.gov/";
    internal const string KeyHeader = "USPTO-API-KEY";

    /// <summary>The case status of one serial number, prosecution history included.</summary>
    internal Task<ConnectorFetch> GetStatusAsync(string serialNumber, string apiKey, TimeSpan minInterval, CancellationToken ct) =>
        GetAsync(
            $"ts/cd/casestatus/sn{Uri.EscapeDataString(serialNumber)}/info",
            apiKey,
            minInterval,
            body => TsdrStatusMapper.Parse(body, serialNumber),
            ct);
}
