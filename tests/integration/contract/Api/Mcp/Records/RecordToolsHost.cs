// TESTS ONLY (spaarkeai-mcp-bff-api-r3 task 012). The one host the record view tools' tests share (the contract tests and the must-not-leak
// tests): the PRODUCTION AddMcpModule / MapMcpEndpoints serving the two production tools (spaarke_show_record, spaarke_get_record_card) behind
// a real JwtBearer scheme on a real listener, over the REAL caller record search (RecordSearchAuthorizationFilter.SearchRecordsAsCallerAsync with
// the real AuthorizationService) and the REAL record-route Read decision (RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync).
// Substituted only at module boundaries (ADR-038): the access-data source and the record index (as the search tools' host does), the caller-rights
// probe's virtual seam, and IDataverseUserClient (the caller's own Dataverse read, the module boundary its documentation names). No
// HttpMessageHandler or IServiceClient mock.

using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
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
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai.RecordSearch;
using Sprk.Bff.Api.Services.Ai.RecordSearch;
using Sprk.Bff.Api.Tests.Api.Mcp.Search;
using Sprk.Bff.Api.Tests.Auth.Admin;
using static Sprk.Bff.Api.Tests.Api.Ai.PlaybookRouteAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Records;

internal sealed class RecordToolsHost : IAsyncDisposable
{
    public const string Matters = "sprk_matters";
    public const string Projects = "sprk_projects";

    public const string EnvironmentUrl = "https://org.crm.dynamics.com";

    public static readonly Guid CallerOid = Guid.Parse("6f0c1a52-0000-4000-8000-000000000012");

    private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes("mcp-contract-test-signing-key-0123456789-0123456789"));

    private readonly WebApplication _app;
    private readonly HttpClient _client;

    private RecordToolsHost(WebApplication app, HttpClient client, SearchToolsWorld world, StubUserClient user, RightsProbe probe)
    {
        _app = app;
        _client = client;
        World = world;
        User = user;
        Probe = probe;
    }

    public SearchToolsWorld World { get; }

    public StubUserClient User { get; }

    public RightsProbe Probe { get; }

    public StubRecordIndex RecordIndex => World.RecordIndex;

    public CapturingLogs Logs => World.Logs;

    /// <summary>
    /// Records whose search-row check does not answer (the read faulted: <see cref="AccessRights.None"/>, <see cref="AccessSnapshot.Faulted"/>):
    /// the search withholds the row and announces ACCESS_CHECK_UNAVAILABLE (GitHub #3701).
    /// </summary>
    public HashSet<Guid> UnansweredRecords => ((FaultableRecordAccess)_app.Services.GetRequiredService<IAccessDataSource>()).Unanswered;

    /// <summary>The caller may read the record: the record routes' decision and the search's row check both say Read.</summary>
    public void Grant(string entitySet, Guid id)
    {
        World.Access.Grant(entitySet, id, AccessRights.Read);
        Probe.Rights[(entitySet, id)] = AccessRights.Read;
    }

    public static async Task<RecordToolsHost> StartAsync(bool mcpEnabled = true)
    {
        var world = new SearchToolsWorld();
        var user = new StubUserClient();
        var probe = new RightsProbe();
        user.CanRead = probe.Rights.ContainsKey;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(world.Logs);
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
        builder.Services.AddMcpModule(builder.Configuration, [typeof(ShowRecordTool), typeof(GetRecordCardTool)]);

        builder.Services.AddHttpContextAccessor();
        builder.Services.RemoveAll<TimeProvider>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.Configure<DataverseOptions>(o => o.EnvironmentUrl = EnvironmentUrl);

        builder.Services.AddSingleton<IAccessDataSource>(new FaultableRecordAccess(world.Access));
        builder.Services.AddScoped<IAuthorizationRule, OperationAccessRule>();
        builder.Services.AddScoped<AuthorizationService>();
        builder.Services.AddSingleton<IRecordSearchService>(world.RecordIndex);
        builder.Services.AddSingleton<CallerRecordAccessProbe>(probe);
        builder.Services.AddSingleton<IDataverseUserClient>(user);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapMcpEndpoints();
        world.RecordIndex.Accessor = app.Services.GetRequiredService<IHttpContextAccessor>();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new RecordToolsHost(app, new HttpClient { BaseAddress = new Uri(address) }, world, user, probe);
    }

    // ---- the MCP route ---------------------------------------------------------------------------------------------

    public Task<JsonElement> CallToolAsync(string tool, object arguments) => RpcAsync("tools/call", new { name = tool, arguments });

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

    // ---- direct handler calls ---------------------------------------------------------------------------------------

    /// <summary>A request context as the MCP route makes it for the caller: authenticated with <c>oid</c> and <c>tid</c>, a bearer token, the host's services.</summary>
    public DefaultHttpContext DirectContext(bool authenticated = true)
    {
        var http = new DefaultHttpContext { RequestServices = _app.Services.CreateScope().ServiceProvider, TraceIdentifier = "trace-012" };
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
/// The access source at its module boundary: the world's source, except that a record listed in <see cref="Unanswered"/> answers as a
/// faulted read (no rights, <see cref="AccessSnapshot.Faulted"/>), which the record search withholds and announces.
/// </summary>
internal sealed class FaultableRecordAccess(IAccessDataSource inner) : IAccessDataSource
{
    public HashSet<Guid> Unanswered { get; } = new();

    public Task<AccessSnapshot> GetUserAccessAsync(string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default) =>
        inner.GetUserAccessAsync(userId, resourceId, userAccessToken, ct);

    public Task<AccessSnapshot> GetRecordAccessAsync(string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default) =>
        Unanswered.Contains(recordId)
            ? Task.FromResult(new AccessSnapshot { UserId = userId, ResourceId = recordId.ToString(), AccessRights = AccessRights.None, Faulted = true })
            : inner.GetRecordAccessAsync(userId, entitySetName, recordId, userAccessToken, ct);
}

/// <summary>The caller-rights probe at its virtual seam: the caller holds what the test grants, nothing otherwise (fails closed).</summary>
internal sealed class RightsProbe : CallerRecordAccessProbe
{
    public RightsProbe()
        : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
    }

    public Dictionary<(string EntitySet, Guid Id), AccessRights> Rights { get; } = new();

    public List<(string EntitySet, Guid Id)> Asked { get; } = [];

    /// <summary>When true, a check does not answer until its token is cancelled (a slow Dataverse).</summary>
    public bool Hangs { get; set; }

    public override async Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
    {
        Asked.Add((entitySet, recordId));
        if (Hangs)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        return (
            !string.IsNullOrEmpty(callerBearerToken) && Rights.TryGetValue((entitySet, recordId), out var rights) ? rights : AccessRights.None);
    }
}

/// <summary>
/// The caller's own Dataverse read at its module boundary. A record read answers only the columns the request selects (as Dataverse does), so
/// a test can see which columns a tool asked for; a record the caller cannot read is a 404 (<see cref="Rows"/> has no entry).
/// </summary>
internal sealed class StubUserClient : IDataverseUserClient
{
    /// <summary>Row JSON by (entity set, id). A property whose name starts with a selected column and continues with <c>@</c> is an annotation of it.</summary>
    public Dictionary<(string EntitySet, Guid Id), Dictionary<string, object?>> Rows { get; } = new();

    /// <summary>Per table logical name, the (column, IsSecured) rows the attribute catalog answers; a missing table is a fault (500).</summary>
    public Dictionary<string, (string Column, bool Secured)[]> Catalog { get; } = new();

    /// <summary>Every read path asked, in order.</summary>
    public List<string> Requests { get; } = [];

    /// <summary>When set, the answer to a read of a table by number or title (a fault, no table right, no caller).</summary>
    public DataverseUserResponse? LookupAnswer { get; set; }

    /// <summary>When set, a read of a table by number or title throws it.</summary>
    public Exception? LookupThrows { get; set; }

    /// <summary>Whether the caller may read a row (row-level security): an unreadable row is not in a table read's answer.</summary>
    public Func<(string EntitySet, Guid Id), bool> CanRead { get; set; } = _ => true;

    /// <summary>Rows Dataverse returns to the caller although the rights check on them does not answer (a throttled check).</summary>
    public HashSet<Guid> RightsCheckFaulted { get; } = [];

    /// <summary>True for a read of a table's rows (<c>set?$select=...&amp;$filter=...</c>), false for a read of one record.</summary>
    public static bool IsLookup(string path) =>
        path.StartsWith(RecordToolsHost.Matters + "?", StringComparison.Ordinal) || path.StartsWith(RecordToolsHost.Projects + "?", StringComparison.Ordinal);

    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
    {
        Requests.Add(relativePath);
        if (relativePath.StartsWith("EntityDefinitions(LogicalName='", StringComparison.Ordinal))
        {
            var table = relativePath["EntityDefinitions(LogicalName='".Length..].Split('\'')[0];
            return Task.FromResult(Catalog.TryGetValue(table, out var rows)
                ? Ok(new Dictionary<string, object?>
                {
                    ["value"] = rows.Select(r => new Dictionary<string, object?> { ["LogicalName"] = r.Column, ["IsSecured"] = r.Secured }).ToArray(),
                })
                : DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.ServiceError, "catalog fault"));
        }

        if (IsLookup(relativePath))
        {
            if (LookupThrows is { } fault)
            {
                return Task.FromException<DataverseUserResponse>(fault);
            }

            return Task.FromResult(LookupAnswer ?? Ok(new Dictionary<string, object?> { ["value"] = RowsMatching(relativePath) }));
        }

        return Task.FromResult(DataverseUserResponse.Fail(404, "not_found", "no such path in the stub"));
    }

    /// <summary>The rows whose filtered column equals the literal, ignoring case (as Dataverse compares text), with the selected columns only.</summary>
    private List<Dictionary<string, object?>> RowsMatching(string path)
    {
        var set = path[..path.IndexOf('?', StringComparison.Ordinal)];
        var options = path[(set.Length + 1)..].Split('&').Select(o => o.Split('=', 2)).ToDictionary(o => o[0], o => Uri.UnescapeDataString(o[1]));
        var terms = System.Text.RegularExpressions.Regex.Matches(options["$filter"], "(\\w+) eq '((?:[^']|'')*)'")
            .Select(m => (Column: m.Groups[1].Value, Value: m.Groups[2].Value.Replace("''", "'", StringComparison.Ordinal))).ToList();
        var idColumn = set[..^1] + "id";
        return Rows
            .Where(r => r.Key.EntitySet == set && (CanRead(r.Key) || RightsCheckFaulted.Contains(r.Key.Id)) && terms.Any(t =>
                r.Value.TryGetValue(t.Column, out var v) && string.Equals(v as string, t.Value, StringComparison.OrdinalIgnoreCase)))
            .Select(r => options["$select"].Split(',').ToDictionary(c => c, c => c == idColumn ? r.Key.Id.ToString("D") : r.Value.GetValueOrDefault(c)))
            .Take(int.Parse(options["$top"], System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
    }

    public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken)
    {
        Requests.Add(relativePath);
        var open = relativePath.IndexOf('(', StringComparison.Ordinal);
        var close = relativePath.IndexOf(')', StringComparison.Ordinal);
        var set = relativePath[..open];
        var id = Guid.Parse(relativePath[(open + 1)..close]);
        var select = relativePath[(relativePath.IndexOf("$select=", StringComparison.Ordinal) + "$select=".Length)..].Split(',');
        if (!Rows.TryGetValue((set, id), out var row))
        {
            return Task.FromResult(DataverseUserResponse.Fail(404, "not_found", "no such record"));
        }

        var body = new Dictionary<string, object?>();
        foreach (var (key, value) in row)
        {
            var column = key.Split('@')[0];
            if (key.StartsWith('@') || select.Contains(column))
            {
                body[key] = value;
            }
        }

        return Task.FromResult(Ok(body));
    }

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The record view tools never write.");

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The record view tools never write.");

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The record view tools never write.");

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The record view tools never write.");

    private static DataverseUserResponse Ok(object body) =>
        DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body));
}

/// <summary>What the record view tests build for a call and read out of a result.</summary>
internal static class RecordToolsTestSupport
{
    public static IDictionary<string, JsonElement> Args(object arguments) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(arguments))!;

    public static JsonElement JsonOf(ModelContextProtocol.Protocol.CallToolResult result) =>
        JsonSerializer.SerializeToElement(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions);

    public static bool IsError(JsonElement result) => result.TryGetProperty("isError", out var e) && e.GetBoolean();

    public static string? Code(JsonElement result) => result.GetProperty("structuredContent").GetProperty("reasonCode").GetString();

    public static string Text(JsonElement result) => result.GetProperty("content")[0].GetProperty("text").GetString()!;

    public static JsonElement Structured(JsonElement result) => result.GetProperty("structuredContent");

    /// <summary>The result as bytes with the per-request correlation id blanked (the one thing two requests differ in).</summary>
    public static string Normalised(JsonElement result) =>
        System.Text.RegularExpressions.Regex.Replace(result.GetRawText(), "\"correlationId\":\"[^\"]*\"", "\"correlationId\":\"<id>\"");

    /// <summary>A matter row as the caller's read returns it (the columns of <c>RecordFieldSets</c> and the row's version).</summary>
    public static Dictionary<string, object?> MatterRow(
        string number = "2026-0142", string title = "Acme v. Globex", string? description = "A dispute over the master services agreement",
        string typeName = "Litigation", string practiceAreaName = "Commercial", string? assignee = "Pat Doe", long version = 4711) =>
        new()
        {
            ["@odata.etag"] = $"W/\"{version}\"",
            ["sprk_matternumber"] = number,
            ["sprk_mattername"] = title,
            ["sprk_matterdescription"] = description,
            ["_sprk_mattertype_value"] = Guid.Parse("11111111-1111-4111-8111-111111111111").ToString("D").ToUpperInvariant(),
            ["_sprk_mattertype_value@OData.Community.Display.V1.FormattedValue"] = typeName,
            ["_sprk_practicearea_value"] = Guid.Parse("22222222-2222-4222-8222-222222222222").ToString("D"),
            ["_sprk_practicearea_value@OData.Community.Display.V1.FormattedValue"] = practiceAreaName,
            ["_sprk_assignedtointernal_value"] = assignee is null ? null : Guid.Parse("33333333-3333-4333-8333-333333333333").ToString("D"),
            ["_sprk_assignedtointernal_value@OData.Community.Display.V1.FormattedValue"] = assignee,
            ["versionnumber"] = version,
        };

    public static Dictionary<string, object?> ProjectRow(string number = "PRJ-0007", string title = "Data room clean-up") =>
        new()
        {
            ["@odata.etag"] = "W/\"900\"",
            ["sprk_projectnumber"] = number,
            ["sprk_projectname"] = title,
            ["sprk_projectdescription"] = "Tidy the data room",
            ["_sprk_projecttype_ref_value"] = Guid.Parse("44444444-4444-4444-8444-444444444444").ToString("D"),
            ["_sprk_projecttype_ref_value@OData.Community.Display.V1.FormattedValue"] = "Transaction",
            ["_sprk_practicearea_value"] = Guid.Parse("22222222-2222-4222-8222-222222222222").ToString("D"),
            ["_sprk_practicearea_value@OData.Community.Display.V1.FormattedValue"] = "Commercial",
            ["_sprk_assignedtointernal_value"] = null,
            ["_sprk_assignedtointernal_value@OData.Community.Display.V1.FormattedValue"] = null,
            ["versionnumber"] = 900L,
        };

    public static RecordSearchResult Hit(Guid id, string title, string number, string type = RecordEntityType.Matter) => new()
    {
        RecordId = id.ToString("D"),
        RecordType = type,
        RecordName = title,
        ConfidenceScore = 0.9,
        ReferenceNumbers = [number],
    };
}
