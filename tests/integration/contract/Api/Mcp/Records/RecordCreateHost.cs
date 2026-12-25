// TESTS ONLY (spaarkeai-mcp-bff-api-r3 task 024). The one host the create tools' tests share (contract, auth, regression): the PRODUCTION
// AddMcpModule / MapMcpEndpoints serving the production tools (spaarke_create_record, spaarke_get_record_draft) behind a real JwtBearer scheme
// on a real listener, over the REAL RecordCreationService (the child-records route's create decision), the REAL RecordDraftStore and the REAL
// RecordPrefillQueue. Substituted only at module boundaries (ADR-038): the tenant cache (in memory, with fault switches), the caller's
// Dataverse client (a scripted Dataverse: WhoAmI, the table privileges), the owner directory, the caller-rights probe and the job
// submission (Service Bus). No HttpMessageHandler or IServiceClient mock.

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
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;
using Sprk.Bff.Api.Tests.Auth.Admin;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.Services.Records;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Records;

internal sealed class RecordCreateHost : IAsyncDisposable
{
    /// <summary>The caller: the owner directory's standard user (its oid is the token's).</summary>
    public static readonly Guid CallerOid = OwnershipDirectory.CallerOid;

    public const string TenantId = McpTestHost.TenantId;

    // Sentinels: each must never appear in a log line, the job payload or a model-visible string (NFR-05, FR-01 f).
    public const string HintSentinel = "SENTINEL-HINT-024-7e1a";
    public const string FileNameSentinel = "SENTINEL-FILENAME-024-c3d9.pdf";

    private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes("mcp-contract-test-signing-key-0123456789-0123456789"));

    private readonly WebApplication _app;
    private readonly HttpClient _client;

    private RecordCreateHost(WebApplication app, HttpClient client, Doubles world)
    {
        _app = app;
        _client = client;
        World = world;
    }

    public Doubles World { get; }

    public CapturingLogs Logs => World.Logs;

    public IServiceProvider Services => _app.Services;

    /// <summary>The doubles and real services one host runs over.</summary>
    internal sealed class Doubles
    {
        public Doubles()
        {
            Time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero));
            Cache = new RecordingTenantCache();
            Dataverse = new SecureChildOwnershipAiToolTests.ScriptedUserClient(OwnershipDirectory.CallerUserId);
            Recording = RouteRecordCreation.Default(OwnershipDirectory.Standard().Resolver(), AppOnly.Object);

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

        public FakeTimeProvider Time { get; }

        public RecordingTenantCache Cache { get; }

        public SecureChildOwnershipAiToolTests.ScriptedUserClient Dataverse { get; }

        /// <summary>The app-only field-mapping writer: strict, so any app-only read or write the decision made would throw.</summary>
        public Mock<IFieldMappingDataverseService> AppOnly { get; } = new(MockBehavior.Strict);

        public RecordCreationService Recording { get; }

        public RightsProbe Probe { get; } = new();

        public Mock<JobSubmissionService> Jobs { get; }

        public List<JobContract> Submitted { get; } = [];

        /// <summary>When set, job submission throws it (Service Bus down).</summary>
        public Exception? JobFault { get; set; }

        public CapturingLogs Logs { get; } = new();

        /// <summary>The drafts stored: the distinct draft records written (queuing the pre-fill rewrites the same record).</summary>
        public int DraftsStored => Cache.Writes.Where(w => w.Resource == RecordDraftStore.MetaResource).Select(w => w.Id).Distinct().Count();

        public void Register(IServiceCollection services)
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
            services.AddSingleton<ITenantCache>(Cache);
            services.AddSingleton<IDataverseUserClient>(Dataverse);
            services.AddSingleton(Recording);
            services.AddSingleton<CallerRecordAccessProbe>(Probe);
            services.AddSingleton<RecordDraftStore>();
            services.AddSingleton(Jobs.Object);
            services.AddScoped<RecordPrefillQueue>();
        }
    }

    public static async Task<RecordCreateHost> StartAsync(bool mcpEnabled = true, Doubles? world = null, TimeSpan? callTimeout = null)
    {
        world ??= new Doubles();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        // The MCP SDK traces whole JSON-RPC messages at Trace/Debug. The shipped configuration runs it at Warning
        // (appsettings.template.json "ModelContextProtocol"); Information here is the stricter of the two levels it could run at
        // (the Default). Every Spaarke category stays at Trace, so the sentinel test sees every line our code writes.
        builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Information);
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
        builder.Services.AddMcpModule(builder.Configuration, [typeof(CreateRecordTool), typeof(GetRecordDraftTool)]);
        builder.Services.AddHttpContextAccessor();
        world.Register(builder.Services);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapMcpEndpoints();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new RecordCreateHost(app, new HttpClient { BaseAddress = new Uri(address), Timeout = callTimeout ?? TimeSpan.FromMinutes(2) }, world);
    }

    public Task<JsonElement> CreateAsync(object arguments) => RpcAsync("tools/call", new { name = CreateRecordTool.ToolName, arguments });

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

    /// <summary>A request context as the MCP route makes it: authenticated with <paramref name="oid"/> and <paramref name="tid"/>, a bearer token.</summary>
    public DefaultHttpContext DirectContext(bool authenticated = true, Guid? oid = null, string? tid = TenantId)
    {
        var http = new DefaultHttpContext { RequestServices = _app.Services.CreateScope().ServiceProvider, TraceIdentifier = "trace-024" };
        var claims = new List<Claim> { new("oid", (oid ?? CallerOid).ToString("D")) };
        if (tid is not null)
        {
            claims.Add(new Claim("tid", tid));
        }

        http.User = new ClaimsPrincipal(authenticated ? new ClaimsIdentity(claims, "Test") : new ClaimsIdentity(claims));
        http.Request.Headers.Authorization = "Bearer caller-token";
        return http;
    }

    /// <summary><see cref="CreateRecordTool.RunAsync"/> as <paramref name="http"/>, over this host's services.</summary>
    public Task<ModelContextProtocol.Protocol.CallToolResult> RunCreateAsync(object arguments, HttpContext? http = null)
    {
        var context = http ?? DirectContext();
        var scope = context.RequestServices;
        return CreateRecordTool.RunAsync(
            RecordToolsTestSupport.Args(arguments), context, World.Cache, World.Recording,
            _app.Services.GetRequiredService<RecordDraftStore>(), scope.GetRequiredService<RecordPrefillQueue>(), World.Dataverse, World.Probe,
            World.Time, _app.Services.GetRequiredService<ILogger<CreateRecordTool>>(), CancellationToken.None);
    }

    /// <summary><see cref="GetRecordDraftTool.RunAsync"/> as <paramref name="http"/>.</summary>
    public Task<ModelContextProtocol.Protocol.CallToolResult> RunGetAsync(string draftId, HttpContext? http = null) =>
        GetRecordDraftTool.RunAsync(
            RecordToolsTestSupport.Args(new { draftId }), http ?? DirectContext(), _app.Services.GetRequiredService<RecordDraftStore>(), CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    // ---- file payloads ------------------------------------------------------------------------------------------------------

    /// <summary>A PDF-named file of <paramref name="bytes"/> bytes (each byte its index, so files differ), as the call sends it.</summary>
    public static object Pdf(string name, int bytes = 64) => new
    {
        name,
        contentType = "application/pdf",
        content = Convert.ToBase64String(Enumerable.Range(0, bytes).Select(i => (byte)(i % 251)).ToArray()),
    };
}
