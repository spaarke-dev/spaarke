// TESTS ONLY (spaarkeai-mcp-bff-api-r3 task 025). The one host the record lookup tool's tests share (the contract tests and the must-not-leak
// tests): the PRODUCTION AddMcpModule / MapMcpEndpoints serving the production tool (spaarke_search_record_lookup) behind a real JwtBearer
// scheme on a real listener. Substituted only at the module boundary (ADR-038): IDataverseUserClient, the caller's own Dataverse read, which
// the tool's documentation names as its only data source. No HttpMessageHandler or IServiceClient mock. NO app-only Dataverse seam is
// registered, so a tool that fell back to an app-only read would have no seam to read from. (With McpServerToolCreateOptions.Services set,
// the MCP SDK binds a handler parameter of an unregistered type as a tool ARGUMENT instead of failing to resolve it, so the no-fallback
// guarantee is that the tool holds only IDataverseUserClient, checked by the single-read assertions in the tests, not by a resolution failure.)

using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Tests.Auth.Admin;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Records;

internal sealed class RecordLookupHost : IAsyncDisposable
{
    public static readonly Guid CallerOid = Guid.Parse("6f0c1a52-0000-4000-8000-000000000025");

    private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes("mcp-contract-test-signing-key-0123456789-0123456789"));

    private readonly WebApplication _app;
    private readonly HttpClient _client;

    private RecordLookupHost(WebApplication app, HttpClient client, LookupUserClient user, CapturingLogs logs)
    {
        _app = app;
        _client = client;
        User = user;
        Logs = logs;
    }

    public LookupUserClient User { get; }

    public CapturingLogs Logs { get; }

    public static async Task<RecordLookupHost> StartAsync(bool mcpEnabled = true)
    {
        var user = new LookupUserClient();
        var logs = new CapturingLogs();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(logs);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:Enabled"] = mcpEnabled ? "true" : "false",
            ["AzureAd:TenantId"] = McpTestHost.TenantId,
            ["AzureAd:ClientId"] = McpTestHost.BffClientId,
        });

        builder.Services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options => options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = $"https://login.microsoftonline.com/{McpTestHost.TenantId}/v2.0",
                ValidAudience = McpTestHost.BffClientId,
                IssuerSigningKey = SigningKey,
            });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimitingModule();
        builder.Services.AddMcpModule(builder.Configuration, [typeof(SearchRecordLookupTool)]);

        builder.Services.AddHttpContextAccessor();
        builder.Services.RemoveAll<TimeProvider>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IDataverseUserClient>(user);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapMcpEndpoints();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new RecordLookupHost(app, new HttpClient { BaseAddress = new Uri(address) }, user, logs);
    }

    public Task<JsonElement> CallToolAsync(object arguments) => RpcAsync("tools/call", new { name = SearchRecordLookupTool.ToolName, arguments });

    public Task<HttpResponseMessage> PostRpcRawAsync(string method, object parameters)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.LegalOperationsRoute)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", McpTestHost.MintToken(CallerOid));
        return _client.SendAsync(request);
    }

    /// <summary>One JSON-RPC call over the production route; returns the <c>result</c> (the transport answers JSON or an SSE stream).</summary>
    public async Task<JsonElement> RpcAsync(string method, object parameters)
    {
        using var response = await PostRpcRawAsync(method, parameters);
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);
        var json = body.TrimStart().StartsWith('{')
            ? body
            : string.Join("\n", body.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].TrimStart()));
        using var doc = JsonDocument.Parse(json.Split('\n').First(l => l.Contains("\"result\"") || l.Contains("\"error\"")));
        doc.RootElement.TryGetProperty("error", out var error).Should().BeFalse($"a JSON-RPC error is a transport failure, not a domain result: {error}");
        return doc.RootElement.GetProperty("result").Clone();
    }

    /// <summary>A request context as the MCP route makes it for the caller: authenticated with <c>oid</c> and <c>tid</c>, a bearer token, the host's services.</summary>
    public DefaultHttpContext DirectContext(bool authenticated = true)
    {
        var http = new DefaultHttpContext { RequestServices = _app.Services.CreateScope().ServiceProvider, TraceIdentifier = "trace-025" };
        var claims = new List<Claim> { new("oid", CallerOid.ToString("D")), new("tid", McpTestHost.TenantId) };
        http.User = new ClaimsPrincipal(authenticated ? new ClaimsIdentity(claims, "Test") : new ClaimsIdentity(claims));
        http.Request.Headers.Authorization = "Bearer caller-token";
        return http;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>
/// The caller's own Dataverse read at its module boundary, for the lookup tool. <see cref="Tables"/> holds, per entity set, the rows THE
/// CALLER can read (Dataverse applies row security before answering, so another business unit's rows are simply not in it); the stub applies
/// what the tool asks of Dataverse: <c>statecode eq 0</c>, the <c>contains()</c> filters (a <c>LIKE</c>: the bracket escapes mean the literal
/// character), <c>$top</c> and <c>$select</c>. An entity set it does not hold is a 404.
/// </summary>
internal sealed class LookupUserClient : IDataverseUserClient
{
    private static readonly Regex Contains = new(@"contains\((?<col>\w+),'(?<lit>(?:[^']|'')*)'\)", RegexOptions.Compiled);

    /// <summary>Rows by entity set; a row's <c>statecode</c> (0 or 1) is what the active filter tests.</summary>
    public Dictionary<string, List<Dictionary<string, object?>>> Tables { get; } = new();

    /// <summary>Every read path asked, in order (as the tool wrote them: still URL-encoded).</summary>
    public List<string> Requests { get; } = [];

    /// <summary>When set, answers every read instead of <see cref="Tables"/> (a fault, a 403, a body with no row list).</summary>
    public Func<DataverseUserResponse>? Override { get; set; }

    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
    {
        Requests.Add(relativePath);
        if (Override is { } answer)
        {
            return Task.FromResult(answer());
        }

        var set = relativePath[..relativePath.IndexOf('?', StringComparison.Ordinal)];
        if (!Tables.TryGetValue(set, out var rows))
        {
            return Task.FromResult(DataverseUserResponse.Fail(404, "not_found", "no such entity set in the stub"));
        }

        var filter = Query(relativePath, "$filter");
        var select = Query(relativePath, "$select").Split(',');
        var top = int.Parse(Query(relativePath, "$top"));
        var likes = Contains.Matches(filter).Select(m => (m.Groups["col"].Value, Literal(m.Groups["lit"].Value))).ToList();

        var matched = rows
            .Where(r => !filter.Contains("statecode eq 0", StringComparison.Ordinal) || Convert.ToInt32(r["statecode"]) == 0)
            .Where(r => likes.Count == 0 || likes.Any(l => r.TryGetValue(l.Item1, out var v) && v is string s && s.Contains(l.Item2, StringComparison.OrdinalIgnoreCase)))
            .Take(top)
            .Select(r => r.Where(kv => select.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value))
            .ToArray();
        return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { value = matched })));
    }

    /// <summary>The decoded value of one query option: options are split on the raw path's ampersands FIRST, as a server does, so an encoded
    /// ampersand in the typed text stays inside its option.</summary>
    private static string Query(string path, string option) =>
        Uri.UnescapeDataString(path[(path.IndexOf('?', StringComparison.Ordinal) + 1)..].Split('&')
            .First(o => o.StartsWith(option + "=", StringComparison.Ordinal))[(option.Length + 1)..]);

    /// <summary>The text a <c>contains()</c> literal matches: quotes undoubled, the <c>LIKE</c> bracket escapes read as the character.</summary>
    private static string Literal(string literal) =>
        literal.Replace("''", "'", StringComparison.Ordinal).Replace("[%]", "%", StringComparison.Ordinal)
            .Replace("[_]", "_", StringComparison.Ordinal).Replace("[[]", "[", StringComparison.Ordinal);

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The lookup tool never writes.");

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The lookup tool never writes.");

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The lookup tool never writes.");

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The lookup tool never writes.");
}
