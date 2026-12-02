using System.Net;
using System.Text;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Membership;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// DI-189 (#3432): one row as the PRODUCTION record read hands it back — <see cref="DataverseWebApiService.RetrieveRecordFieldsAsync"/>
/// over a scripted Dataverse answering the row's own JSON. A caller's test returns this dictionary from its mocked
/// <see cref="IFieldMappingDataverseService"/>, so the caller is proven against the value types the real reader boxes (a whole
/// number as <see cref="long"/>, any other number as <see cref="double"/>, a two-option as <see cref="bool"/>), never against the
/// types a hand-written fake happens to use.
/// </summary>
/// <remarks>Not a transport mock of the code under test (ADR-038 §7 B1): the HTTP is the reader's, which is only the source of the
/// row; the caller under test receives the reader's real output.</remarks>
public static class RealRecordRead
{
    /// <summary>The service URL the scripted Dataverse answers.</summary>
    public const string ServiceUrl = "https://test.crm.dynamics.com";

    /// <summary>
    /// <paramref name="fields"/> of one <paramref name="table"/> row whose Web API body is <paramref name="rowJson"/> (a JSON object,
    /// as Dataverse returns it, annotations included); <see langword="null"/> answers 404, as a missing row does.
    /// </summary>
    public static Task<Dictionary<string, object?>> ReadAsync(string table, string? rowJson, params string[] fields) =>
        new Reader(new HttpClient(new Wire(table, rowJson)))
            .RetrieveRecordFieldsAsync(table, Guid.Parse("18918918-9189-4189-8189-189189189189"), fields, CancellationToken.None);

    /// <summary>The whole row of <paramref name="rowJson"/> read through the production reader, every top-level property asked for.</summary>
    public static Task<Dictionary<string, object?>> ReadAllAsync(string table, string rowJson)
    {
        using var document = System.Text.Json.JsonDocument.Parse(rowJson);
        var fields = document.RootElement.EnumerateObject()
            .Select(p => p.Name)
            .Where(n => !n.Contains('@', StringComparison.Ordinal))
            .ToArray();
        return ReadAsync(table, rowJson, fields);
    }

    /// <summary>
    /// A hand-built row as the production reader would hand it back: <paramref name="row"/> written as Dataverse's JSON (a string,
    /// <see cref="Guid"/> or <see cref="DateTime"/> as a JSON string; any number as a JSON number; a bool; null) and read through
    /// <see cref="ReadAsync"/>. An empty row is the 404 answer (no columns). Any other value type throws: it has no Web API form.
    /// </summary>
    public static Task<Dictionary<string, object?>> AsReadAsync(string table, IReadOnlyDictionary<string, object?> row)
    {
        if (row.Count == 0)
            return Task.FromResult(new Dictionary<string, object?>());

        var json = new StringBuilder("{");
        foreach (var (column, value) in row)
        {
            if (json.Length > 1)
                json.Append(',');
            json.Append(System.Text.Json.JsonSerializer.Serialize(column)).Append(':').Append(value switch
            {
                null => "null",
                bool flag => flag ? "true" : "false",
                string or Guid or DateTime or DateTimeOffset => System.Text.Json.JsonSerializer.Serialize(value),
                int or long or short or decimal or double or float => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
                _ => throw new ArgumentException($"{column}: a {value.GetType().Name} has no Web API JSON form.", nameof(row)),
            });
        }

        return ReadAsync(table, json.Append('}').ToString(), row.Keys.ToArray());
    }

    private sealed class Wire(string table, string? rowJson) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains($"EntityDefinitions(LogicalName='{table}')", StringComparison.Ordinal))
            {
                return Task.FromResult(Json(HttpStatusCode.OK,
                    "{\"EntitySetName\":\"" + table + "s\",\"MetadataId\":\"00000000-0000-0000-0000-000000000001\"}"));
            }

            if (url.Contains($"/{table}s(", StringComparison.Ordinal))
            {
                return Task.FromResult(rowJson is null
                    ? Json(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"0x80040217\",\"message\":\"Does Not Exist\"}}")
                    : Json(HttpStatusCode.OK, rowJson));
            }

            return Task.FromResult(Json(HttpStatusCode.NotFound, "{}"));
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    /// <summary>The production Web API service, through its protected test constructor with a static token.</summary>
    private sealed class Reader(HttpClient http) : DataverseWebApiService(
        http,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = ServiceUrl,
        }).Build(),
        NullLogger<DataverseWebApiService>.Instance,
        new NullMembershipCacheInvalidator(NullLogger<NullMembershipCacheInvalidator>.Instance),
        confidentialClients: null,
        credential: new StaticTokenCredential());

    private sealed class StaticTokenCredential : TokenCredential
    {
        private static readonly AccessToken Token = new("test-token", DateTimeOffset.MaxValue);

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => Token;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(Token);
    }
}
