// TESTS ONLY (spaarkeai-mcp-bff-api-r3 task 042). The one host the update tool's tests share (the contract tests and the must-not-leak tests):
// the PRODUCTION AddMcpModule / MapMcpEndpoints serving the production tools (spaarke_update_record, and spaarke_get_record_draft, which the
// record card reads the proposal with) behind a real JwtBearer scheme on a real listener, over the REAL caller record search and record-route
// Read decision (as RecordToolsHost), the REAL lookup search (SearchRecordLookupTool.SearchAsync), the REAL RecordUpdateService, RecordDraftStore
// and RecordPrefillQueue. Substituted only at module boundaries (ADR-038): the access-data source and the record index, the caller-rights probe,
// IDataverseUserClient (the caller's own Dataverse reads; every write throws and is recorded), the tenant cache (in memory, with fault
// switches) and the job submission (Service Bus). No HttpMessageHandler or IServiceClient mock.

using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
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
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.RecordSearch;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;
using Sprk.Bff.Api.Tests.Api.Mcp.Search;
using Sprk.Bff.Api.Tests.Auth.Admin;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Services.Records;
using Spaarke.Dataverse;
using static Sprk.Bff.Api.Tests.Api.Ai.PlaybookRouteAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Records;

internal sealed class RecordUpdateHost : IAsyncDisposable
{
    public const string Matters = RecordToolsHost.Matters;
    public const string Projects = RecordToolsHost.Projects;

    public static readonly Guid CallerOid = RecordToolsHost.CallerOid;

    public static readonly Guid MatterId = Guid.Parse("a1b2c3d4-0000-4000-8000-000000000042");
    public static readonly Guid ProjectId = Guid.Parse("a1b2c3d4-0000-4000-8000-000000000043");

    /// <summary>The matter's current Matter Type, Practice Area and Assigned To ids (as <see cref="RecordToolsTestSupport.MatterRow"/> holds them).</summary>
    public static readonly Guid CurrentTypeId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    public static readonly Guid CurrentPracticeAreaId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    public static readonly Guid CurrentAssigneeId = Guid.Parse("33333333-3333-4333-8333-333333333333");

    /// <summary>Contacts the caller can read.</summary>
    public static readonly Guid PatId = CurrentAssigneeId;
    public static readonly Guid JordanId = Guid.Parse("33333333-0000-4000-8000-0000000000a1");
    public static readonly Guid AlexOneId = Guid.Parse("33333333-0000-4000-8000-0000000000b1");
    public static readonly Guid AlexTwoId = Guid.Parse("33333333-0000-4000-8000-0000000000b2");

    /// <summary>Practice areas the caller can read.</summary>
    public static readonly Guid CommercialId = CurrentPracticeAreaId;
    public static readonly Guid EmploymentId = Guid.Parse("22222222-0000-4000-8000-0000000000c1");

    // Sentinels: each must never appear in a log line, the job payload or a model-visible string (NFR-05, FR-10 c).
    public const string ValueSentinel = "SENTINEL-VALUE-042-5b7e";
    public const string FileNameSentinel = "SENTINEL-FILENAME-042-9d2c.pdf";

    private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes("mcp-contract-test-signing-key-0123456789-0123456789"));

    private readonly WebApplication _app;
    private readonly HttpClient _client;

    private RecordUpdateHost(WebApplication app, HttpClient client, Doubles world)
    {
        _app = app;
        _client = client;
        World = world;
    }

    public Doubles World { get; }

    public CapturingLogs Logs => World.Search.Logs;

    public IServiceProvider Services => _app.Services;

    public RecordDraftStore Drafts => _app.Services.GetRequiredService<RecordDraftStore>();

    /// <summary>The doubles one host runs over.</summary>
    internal sealed class Doubles
    {
        public Doubles()
        {
            Time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero));
            Cache = new RecordingTenantCache();
            var options = new Mock<IOptions<ServiceBusOptions>>();
            options.Setup(o => o.Value).Returns(new ServiceBusOptions());
            Jobs = new Mock<JobSubmissionService>(
                MockBehavior.Loose, options.Object, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
            Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
                .Callback<JobContract, CancellationToken>((job, _) =>
                {
                    if (JobFault is { } fault)
                    {
                        throw fault;
                    }

                    Submitted.Add(job);
                })
                .Returns(Task.CompletedTask);
        }

        public SearchToolsWorld Search { get; } = new();

        public UpdateUserClient User { get; } = new();

        public RightsProbe Probe { get; } = new();

        public FakeTimeProvider Time { get; }

        public RecordingTenantCache Cache { get; }

        public Mock<JobSubmissionService> Jobs { get; }

        public List<JobContract> Submitted { get; } = [];

        /// <summary>When set, job submission throws it (Service Bus down).</summary>
        public Exception? JobFault { get; set; }

        /// <summary>The proposals stored: the distinct draft records written (queuing the pre-fill rewrites the same record).</summary>
        public int DraftsStored => Cache.Writes.Where(w => w.Resource == RecordDraftStore.MetaResource).Select(w => w.Id).Distinct().Count();
    }

    /// <summary>The caller may read the record: the record routes' decision and the search's row check both say Read.</summary>
    public void Grant(string entitySet, Guid id)
    {
        World.Search.Access.Grant(entitySet, id, AccessRights.Read);
        World.Probe.Rights[(entitySet, id)] = AccessRights.Read;
    }

    /// <summary>
    /// A host with a readable matter (2026-0142, "Acme v. Globex") and project (PRJ-0007), both in the search index, and the lookup rows
    /// the caller can read: contacts Pat Doe (the matter's current assignee), Jordan Lee and two Alex Kims; practice areas Commercial (the
    /// matter's current one) and Employment.
    /// </summary>
    public static async Task<RecordUpdateHost> StartWithRecordsAsync(bool mcpEnabled = true)
    {
        var host = await StartAsync(mcpEnabled);
        host.Grant(Matters, MatterId);
        host.Grant(Projects, ProjectId);
        host.World.User.Records.Rows[(Matters, MatterId)] = RecordToolsTestSupport.MatterRow();
        host.World.User.Records.Rows[(Projects, ProjectId)] = RecordToolsTestSupport.ProjectRow();
        host.World.Search.RecordIndex.Returns(
            RecordToolsTestSupport.Hit(MatterId, "Acme v. Globex", "2026-0142"),
            RecordToolsTestSupport.Hit(ProjectId, "Data room clean-up", "PRJ-0007", Sprk.Bff.Api.Models.Ai.RecordSearch.RecordEntityType.Project));
        host.World.User.Lookups.Tables["contacts"] =
        [
            Contact(PatId, "Pat Doe", "pat.doe@contoso.com"),
            Contact(JordanId, "Jordan Lee", "jordan.lee@contoso.com"),
            Contact(AlexOneId, "Alex Kim", "alex.kim@contoso.com"),
            Contact(AlexTwoId, "Alex Kim", "akim@contoso.com"),
        ];
        host.World.User.Lookups.Tables["sprk_practicearea_refs"] =
        [
            Reference("sprk_practicearea_refid", "sprk_practiceareaname", CommercialId, "Commercial"),
            Reference("sprk_practicearea_refid", "sprk_practiceareaname", EmploymentId, "Employment"),
        ];
        return host;
    }

    public static Dictionary<string, object?> Contact(Guid id, string name, string email) =>
        new() { ["contactid"] = id.ToString("D"), ["fullname"] = name, ["emailaddress1"] = email, ["statecode"] = 0 };

    public static Dictionary<string, object?> Reference(string idColumn, string nameColumn, Guid id, string name) =>
        new() { [idColumn] = id.ToString("D"), [nameColumn] = name, ["statecode"] = 0 };

    public static async Task<RecordUpdateHost> StartAsync(bool mcpEnabled = true)
    {
        var world = new Doubles();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        // The MCP SDK traces whole JSON-RPC messages at Trace/Debug; the shipped configuration runs it at Warning. Every Spaarke category stays
        // at Trace, so the sentinel test sees every line our code writes (as RecordCreateHost).
        builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Information);
        builder.Logging.AddProvider(world.Search.Logs);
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
        builder.Services.AddMcpModule(builder.Configuration, [typeof(UpdateRecordTool), typeof(GetRecordDraftTool)]);
        builder.Services.AddHttpContextAccessor();
        builder.Services.RemoveAll<TimeProvider>();
        builder.Services.AddSingleton<TimeProvider>(world.Time);
        builder.Services.Configure<DataverseOptions>(o => o.EnvironmentUrl = RecordToolsHost.EnvironmentUrl);

        // The record resolver's boundaries (as RecordToolsHost).
        builder.Services.AddSingleton<IAccessDataSource>(new FaultableRecordAccess(world.Search.Access));
        builder.Services.AddScoped<IAuthorizationRule, OperationAccessRule>();
        builder.Services.AddScoped<AuthorizationService>();
        builder.Services.AddSingleton<IRecordSearchService>(world.Search.RecordIndex);
        builder.Services.AddSingleton<CallerRecordAccessProbe>(world.Probe);
        builder.Services.AddSingleton<IDataverseUserClient>(world.User);

        // The draft store, the pre-fill queue and the update service: production classes over the cache and Service Bus doubles.
        builder.Services.AddSingleton<ITenantCache>(world.Cache);
        builder.Services.AddSingleton<RecordDraftStore>();
        builder.Services.AddSingleton(world.Jobs.Object);
        builder.Services.AddScoped<RecordPrefillQueue>();
        builder.Services.AddScoped(sp => new RecordUpdateService(
            sp.GetRequiredService<IDataverseUserClient>(),
            new StampWorld().AfterWriteRestamp,
            sp.GetRequiredService<ILogger<RecordUpdateService>>(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            Sprk.Bff.Api.Tests.TestInfrastructure.SecureRootFilingGateFixtures.NothingSecure(),
            requests: sp.GetRequiredService<IHttpContextAccessor>()));

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapMcpEndpoints();
        world.Search.RecordIndex.Accessor = app.Services.GetRequiredService<IHttpContextAccessor>();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new RecordUpdateHost(app, new HttpClient { BaseAddress = new Uri(address) }, world);
    }

    // ---- the MCP route ---------------------------------------------------------------------------------------------

    public Task<JsonElement> UpdateAsync(object arguments) => RpcAsync("tools/call", new { name = UpdateRecordTool.ToolName, arguments });

    public Task<JsonElement> GetDraftAsync(string draftId) =>
        RpcAsync("tools/call", new { name = GetRecordDraftTool.ToolName, arguments = new { draftId } });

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

    /// <summary>A request context as the MCP route makes it: authenticated with <paramref name="oid"/> and <paramref name="tid"/>, a bearer token.</summary>
    public DefaultHttpContext DirectContext(bool authenticated = true, Guid? oid = null, string? tid = McpTestHost.TenantId)
    {
        var http = new DefaultHttpContext { RequestServices = _app.Services.CreateScope().ServiceProvider, TraceIdentifier = "trace-042" };
        var claims = new List<Claim> { new("oid", (oid ?? CallerOid).ToString("D")) };
        if (tid is not null)
        {
            claims.Add(new Claim("tid", tid));
        }

        http.User = new ClaimsPrincipal(authenticated ? new ClaimsIdentity(claims, "Test") : new ClaimsIdentity(claims));
        http.Request.Headers.Authorization = "Bearer caller-token";
        return http;
    }

    /// <summary><see cref="UpdateRecordTool.RunAsync"/> as <paramref name="http"/> (the route's caller by default), over this host's services.</summary>
    public Task<ModelContextProtocol.Protocol.CallToolResult> RunUpdateAsync(object arguments, HttpContext? http = null)
    {
        var context = http ?? DirectContext();
        var scope = context.RequestServices;
        return UpdateRecordTool.RunAsync(
            RecordToolsTestSupport.Args(arguments), context, World.Cache, Drafts, scope.GetRequiredService<RecordPrefillQueue>(),
            scope.GetRequiredService<RecordUpdateService>(), World.User, World.Probe, World.Time,
            _app.Services.GetRequiredService<ILogger<UpdateRecordTool>>(), CancellationToken.None);
    }

    /// <summary>The stored proposal of <paramref name="wireDraftId"/> for the route's caller (null when it is not there).</summary>
    public async Task<RecordDraft?> ReadDraftAsync(string wireDraftId) =>
        (await Drafts.GetAsync(
            RecordDraftOwner.TryCreate(McpTestHost.TenantId, CallerOid.ToString("D"))!, Guid.Parse(wireDraftId).ToString("N"))).Value;

    /// <summary>
    /// Writes <paramref name="proposals"/> as the pre-fill job leaves them (task 023): keyed by field key, current value null, display names for
    /// lookups, source file; the draft stays as it is otherwise.
    /// </summary>
    public async Task SeedFileProposalsAsync(string wireDraftId, params RecordDraftChange[] proposals)
    {
        var owner = RecordDraftOwner.TryCreate(McpTestHost.TenantId, CallerOid.ToString("D"))!;
        var written = await Drafts.UpdateAsync(
            owner, Guid.Parse(wireDraftId).ToString("N"), d => d with { Proposal = d.Proposal! with { FileProposals = proposals } });
        written.IsOk.Should().BeTrue();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>
/// The caller's own Dataverse client at its module boundary: the record read and attribute catalog of <see cref="StubUserClient"/>
/// (<see cref="Records"/>), the lookup reads of <see cref="LookupUserClient"/> (<see cref="Lookups"/>). Every write is recorded in
/// <see cref="Writes"/> and throws: the update tool stages only (NFR-04).
/// </summary>
internal sealed class UpdateUserClient : IDataverseUserClient
{
    public StubUserClient Records { get; } = new();

    public LookupUserClient Lookups { get; } = new();

    /// <summary>Every write attempted (method and path).</summary>
    public List<string> Writes { get; } = [];

    /// <summary>Every read path asked, in order.</summary>
    public List<string> Reads { get; } = [];

    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
    {
        Reads.Add(relativePath);
        return relativePath.StartsWith("EntityDefinitions(", StringComparison.Ordinal) || StubUserClient.IsLookup(relativePath)
            ? Records.GetAsync(relativePath, cancellationToken)
            : Lookups.GetAsync(relativePath, cancellationToken);
    }

    public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken)
    {
        Reads.Add(relativePath);
        return Records.GetWithFormattedValuesAsync(relativePath, cancellationToken);
    }

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
        Write("POST " + absoluteApiPath);

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
        Write("POST " + absoluteApiPath);

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
        Write("PATCH " + relativePath);

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken) =>
        Write("PATCH " + relativePath);

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
        Write("DELETE " + relativePath);

    private Task<DataverseUserResponse> Write(string what)
    {
        Writes.Add(what);
        throw new InvalidOperationException("spaarke_update_record stages only; it never writes to Dataverse.");
    }
}
