using System.Net;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502: the one place that sends a request to the USPTO Open Data Portal (<see cref="ConnectorClient"/> has the
/// queue, the pacing and the answers).
/// </summary>
internal sealed class OdpClient(IHttpClientFactory clients, TimeProvider time)
    : ConnectorClient(clients, time, HttpClientName, KeyHeader, OdpPollerJob.Code, HttpStatusCode.NotFound)
{
    internal const string HttpClientName = "uspto-odp";
    internal const string BaseAddress = "https://api.uspto.gov/";
    internal const string KeyHeader = "X-API-KEY";

    /// <summary>The transaction history of one application.</summary>
    internal Task<ConnectorFetch> GetTransactionsAsync(string applicationNumber, string apiKey, TimeSpan minInterval, CancellationToken ct) =>
        GetAsync(
            $"api/v1/patent/applications/{Uri.EscapeDataString(applicationNumber)}/transactions",
            apiKey,
            minInterval,
            body => OdpEventMapper.Parse(body, applicationNumber),
            ct);
}
