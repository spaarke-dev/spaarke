// Test double shared by the regression tests for GitHub issue #3373 (a document's chunks are all removed, not only the first
// search page). It is the HTTP transport underneath a REAL Azure SDK SearchClient, so the SDK's own request and response
// handling runs and the wire is the assertion.

using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core.Pipeline;
using Azure.Search.Documents;
using Microsoft.Extensions.Logging;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// An index holding <c>chunkCount</c> chunks of one document. Searches honour skip/top over the rows still in the index; a delete
/// request removes its rows from every later search (as a real index eventually does) and is refused with 400 when it carries
/// more than 1,000 actions, as the service does; keys in <see cref="RefusedIds"/> are reported as failed and stay in the index.
/// </summary>
internal sealed class FakeChunkIndex : HttpMessageHandler
{
    public FakeChunkIndex(int chunkCount, string idPrefix, IEnumerable<string>? refusedIds = null)
    {
        AllIds = Enumerable.Range(0, chunkCount).Select(i => $"{idPrefix}{i}").ToList();
        Rows = [.. AllIds];
        RefusedIds = new HashSet<string>(refusedIds ?? [], StringComparer.Ordinal);
    }

    /// <summary>Every chunk id the index started with.</summary>
    public List<string> AllIds { get; }

    /// <summary>The ids currently in the index (originals not yet deleted, plus anything uploaded).</summary>
    public List<string> Rows { get; }

    /// <summary>Keys a delete reports as failed (status false); they stay in the index.</summary>
    public HashSet<string> RefusedIds { get; }

    /// <summary>Every id sent for deletion, in order (a refused id is still listed).</summary>
    public List<string> DeletedIds { get; } = [];

    public List<int> DeleteBatchSizes { get; } = [];
    public List<string> Filters { get; } = [];

    /// <summary>The order the index saw its requests: "search", "delete" or "upload".</summary>
    public List<string> Operations { get; } = [];

    /// <summary>Wraps this index in a real <see cref="SearchClient"/> whose only fake part is the HTTP transport.</summary>
    public SearchClient CreateSearchClient(string indexName) => new(
        new Uri("https://test-search.search.windows.net"),
        indexName,
        new Azure.AzureKeyCredential(Guid.NewGuid().ToString("N")),
        new SearchClientOptions { Transport = new HttpClientTransport(new HttpClient(this)), Retry = { MaxRetries = 0 } });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;

        if (path.Contains("search.index", StringComparison.OrdinalIgnoreCase))
        {
            return IndexActions(root);
        }

        // search.post.search
        Operations.Add("search");
        if (root.TryGetProperty("filter", out var filter) && filter.ValueKind == JsonValueKind.String)
        {
            Filters.Add(filter.GetString()!);
        }

        var top = root.TryGetProperty("top", out var t) ? t.GetInt32() : 50;
        var skip = root.TryGetProperty("skip", out var s) ? s.GetInt32() : 0;
        var page = Rows.Skip(skip).Take(top).Select(id => $"{{\"@search.score\":1.0,\"id\":\"{id}\"}}");
        return Respond(HttpStatusCode.OK, $"{{\"value\":[{string.Join(",", page)}]}}");
    }

    private HttpResponseMessage IndexActions(JsonElement root)
    {
        var actions = root.GetProperty("value").EnumerateArray().ToList();
        if (actions.Count > 1000)
        {
            return Respond(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"Too many actions in the batch.\"}}");
        }

        var isDelete = actions.Count > 0 && actions[0].GetProperty("@search.action").GetString() == "delete";
        Operations.Add(isDelete ? "delete" : "upload");
        if (isDelete)
        {
            DeleteBatchSizes.Add(actions.Count);
        }

        var results = new List<string>();
        var anyRefused = false;
        foreach (var action in actions)
        {
            var id = action.GetProperty("id").GetString()!;
            if (!isDelete)
            {
                if (!Rows.Contains(id))
                {
                    Rows.Add(id);
                }

                results.Add($"{{\"key\":\"{id}\",\"status\":true,\"errorMessage\":null,\"statusCode\":200}}");
                continue;
            }

            DeletedIds.Add(id);
            if (RefusedIds.Contains(id))
            {
                anyRefused = true;
                results.Add($"{{\"key\":\"{id}\",\"status\":false,\"errorMessage\":\"refused\",\"statusCode\":409}}");
                continue;
            }

            Rows.Remove(id);
            results.Add($"{{\"key\":\"{id}\",\"status\":true,\"errorMessage\":null,\"statusCode\":200}}");
        }

        return Respond(anyRefused ? (HttpStatusCode)207 : HttpStatusCode.OK, $"{{\"value\":[{string.Join(",", results)}]}}");
    }

    private static HttpResponseMessage Respond(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

/// <summary>Keeps what a component logged so a test can assert its level.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception)));
}
