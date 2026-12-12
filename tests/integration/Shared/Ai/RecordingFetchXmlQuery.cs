using System.Text.Json;
using Sprk.Bff.Api.Services.Communication;

/// <summary>
/// An <see cref="IImpersonatedCommunicationQuery"/> that records each impersonated read — entity set, caller and the
/// decoded <c>fetchXml</c> query option — and answers with scripted rows or a scripted fault. It mirrors the real
/// primitive's refusal of an empty caller (<c>DataverseWebApiService.RetrieveMultipleImpersonatedAsync</c>), so a test
/// exercises the true contract. Used by the QueryDataverse node suites (#4179).
/// </summary>
/// <remarks>Global namespace, like <c>TestSessionOwner</c>: referenced from several suites.</remarks>
public sealed class RecordingFetchXmlQuery : IImpersonatedCommunicationQuery
{
    public List<(string EntitySet, Guid Caller, string? FetchXml)> Calls { get; } = new();

    public IReadOnlyList<Dictionary<string, JsonElement>> Rows { get; set; } = Array.Empty<Dictionary<string, JsonElement>>();

    public Exception? Fault { get; set; }

    /// <summary>The decoded FetchXML of every call, in order.</summary>
    public IEnumerable<string?> Fetches => Calls.Select(c => c.FetchXml);

    public Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(
        string entitySetName, string? odataQuery, Guid callerSystemUserId, CancellationToken ct)
    {
        if (callerSystemUserId == Guid.Empty)
            throw new ArgumentException("An impersonated read requires a non-empty caller systemuserid.", nameof(callerSystemUserId));

        const string prefix = "fetchXml=";
        var fetchXml = odataQuery is not null && odataQuery.StartsWith(prefix, StringComparison.Ordinal)
            ? Uri.UnescapeDataString(odataQuery[prefix.Length..])
            : null;
        Calls.Add((entitySetName, callerSystemUserId, fetchXml));

        if (Fault is not null)
            throw Fault;

        return Task.FromResult(Rows);
    }

    /// <summary>One Web API row parsed from JSON, as <c>RetrieveMultipleImpersonatedAsync</c> returns it.</summary>
    public static Dictionary<string, JsonElement> Row(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
}
