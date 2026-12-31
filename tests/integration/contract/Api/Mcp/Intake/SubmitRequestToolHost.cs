// TESTS ONLY (spaarke-intake-pipeline-r1 task 044, submit half). The host the two submit tools' contract tests share.

using System.Net;
using System.Net.Http.Headers;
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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.Services.Communication;
using CapturingLoggerProvider = Sprk.Bff.Api.Tests.Api.Mcp.Tasks.CapturingLoggerProvider;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Intake;

/// <summary>
/// The production MCP module serving <see cref="SubmitRequestTool"/> and <see cref="CommitRequestSubmitTool"/> on a real Kestrel listener behind
/// a real JwtBearer scheme, with the real <see cref="McpIdempotency"/> over an in-memory cache.
/// </summary>
/// <remarks>
/// SUBSTITUTED: the service's answers (<see cref="ScriptedSubmit"/>, so each outcome can be set and every call is counted) and Dataverse (in
/// memory). The tools over the REAL service are in <c>tests/integration/auth/Mcp/Intake/SubmitRequestToolsAuthTests.cs</c>.
/// </remarks>
internal sealed class SubmitRequestToolHost : IAsyncDisposable
{
    internal const string EnvironmentUrl = "https://spaarke-test.crm.dynamics.com";
    internal const string FileName = "PRIVATE-stored.docx";
    internal const string Number = "RQST-0044";

    internal static readonly Guid Document = Guid.Parse("04400000-0000-4000-8000-0000000000d1");
    internal static readonly Guid Other = Guid.Parse("04400000-0000-4000-8000-0000000000d2");
    internal static readonly Guid Card = Guid.Parse("04400000-0000-4000-8000-0000000000ca");
    internal static readonly Guid Request = Guid.Parse("04400000-0000-4000-8000-0000000000e1");
    internal static readonly Guid Alex = Guid.Parse("04400000-0000-4000-8000-0000000000aa");
    internal static readonly Guid Robin = Guid.Parse("04400000-0000-4000-8000-0000000000ab");

    private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes("mcp-contract-test-signing-key-0123456789-0123456789"));

    private readonly WebApplication _app;
    private readonly HttpClient _client;

    private SubmitRequestToolHost(WebApplication app, HttpClient client, SubmitAsRequestWorld world, ScriptedSubmit submit, CapturingLoggerProvider logs)
    {
        _app = app;
        _client = client;
        World = world;
        Submit = submit;
        Logs = logs;
    }

    public SubmitAsRequestWorld World { get; }

    public ScriptedSubmit Submit { get; }

    public CapturingLoggerProvider Logs { get; }

    public string Token { get; } = McpTestHost.MintToken(Alex);

    public static async Task<SubmitRequestToolHost> StartAsync()
    {
        var world = new SubmitAsRequestWorld();
        world.SeedDocument(Document, FileName);
        world.SeedDocument(Other, "PRIVATE-other.docx");
        world.Dataverse.Seed(new Entity(IntakeRunStore.RequestEntity, Request) { ["sprk_servicerequestnumber"] = Number });
        var submit = new ScriptedSubmit(world);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        var logs = new CapturingLoggerProvider();
        builder.Logging.AddProvider(logs);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:Enabled"] = "true",
            ["AzureAd:TenantId"] = McpTestHost.TenantId,
            ["AzureAd:ClientId"] = McpTestHost.BffClientId,
        });

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(TimeProvider.System);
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
        builder.Services.AddMcpModule(builder.Configuration, [typeof(SubmitRequestTool), typeof(CommitRequestSubmitTool)]);
        builder.Services.Configure<DataverseOptions>(o => o.EnvironmentUrl = EnvironmentUrl);
        builder.Services.AddSingleton<ITenantCache>(new InMemoryTenantCache());
        builder.Services.AddSingleton<IntakeDocumentSubmit>(submit);
        builder.Services.AddSingleton(world.Intake.Service());
        builder.Services.AddSingleton<IGenericEntityService>(world.Dataverse.Object);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapMcpEndpoints();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new SubmitRequestToolHost(app, new HttpClient { BaseAddress = new Uri(address) }, world, submit, logs);
    }

    public Task<JsonElement> OpenAsync(object arguments) => CallAsync(SubmitRequestTool.ToolName, arguments);

    /// <summary>One press of the card's Submit.</summary>
    public Task<JsonElement> PressAsync(Guid? document = null, string? requestType = null, Guid? cardKey = null, string? token = null)
    {
        var arguments = new Dictionary<string, string> { ["documentId"] = (document ?? Document).ToString(), ["idempotencyKey"] = (cardKey ?? Card).ToString() };
        if (requestType is not null)
        {
            arguments["requestType"] = requestType;
        }

        return CallAsync(CommitRequestSubmitTool.ToolName, arguments, token);
    }

    public Task<JsonElement> CallAsync(string tool, object arguments, string? token = null) =>
        RpcAsync("tools/call", new { name = tool, arguments }, token);

    public async Task<JsonElement> RpcAsync(string method, object parameters, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.LegalOperationsRoute)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? Token);

        using var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);
        var json = body.TrimStart().StartsWith('{')
            ? body
            : string.Join("\n", body.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].TrimStart()));
        using var doc = JsonDocument.Parse(json.Split('\n').First(l => l.Contains("\"result\"") || l.Contains("\"error\"")));
        doc.RootElement.TryGetProperty("error", out var error).Should().BeFalse($"a JSON-RPC error is a transport failure, not a domain result: {error}");
        return doc.RootElement.GetProperty("result").Clone();
    }

    public static bool IsError(JsonElement result) => RequestStatusToolHost.IsError(result);

    public static string TextOf(JsonElement result) => RequestStatusToolHost.TextOf(result);

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>The submit service with set answers. It records what each tool asked, and as whom.</summary>
internal sealed class ScriptedSubmit(SubmitAsRequestWorld world) : IntakeDocumentSubmit(
    world.Intake.Bed.Options,
    Mock.Of<IAuthorizationService>(),
    new CallerRecordAccessProbe(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance),
    world.Dataverse.Object,
    Filing(world),
    world.Intake.Service(),
    world.Pointers.Build(),
    world.Intake.Spe.Object,
    NullLogger<IntakeDocumentSubmit>.Instance)
{
    internal sealed record ReadCall(IntakeSubmitCaller Person, string? Token, Guid Document);

    internal sealed record SubmitCall(IntakeSubmitCaller Person, string? Token, Guid Document, int? RequestType, Guid CardKey);

    public bool On { get; set; } = true;

    public IntakeDocumentRead Read { get; set; } = IntakeDocumentRead.Allowed;

    /// <summary>What a submit answers; a submitted request by default.</summary>
    public Func<CancellationToken, Task<IntakeDocumentSubmitResult>> Answer { get; set; } = _ => Task.FromResult(Submitted(SubmitRequestToolHost.Request));

    public List<ReadCall> Reads { get; } = [];

    public List<SubmitCall> Submits { get; } = [];

    public override bool IsOn => On;

    public static IntakeDocumentSubmitResult Submitted(Guid request) =>
        new(IntakeDocumentSubmitOutcome.Submitted, request, Guid.NewGuid(), Created: true);

    public void Answers(IntakeDocumentSubmitOutcome outcome) => Answer = _ => Task.FromResult(new IntakeDocumentSubmitResult(outcome));

    public override Task<IntakeDocumentRead> MayReadAsync(HttpContext http, IntakeSubmitCaller person, string? token, Guid documentId, CancellationToken ct)
    {
        lock (Reads)
        {
            Reads.Add(new ReadCall(person, token, documentId));
        }

        return Task.FromResult(Read);
    }

    public override Task<IntakeDocumentSubmitResult> SubmitAsync(
        HttpContext http, IntakeSubmitCaller person, string? token, Guid documentId, int? requestType, Guid cardKey, CancellationToken ct)
    {
        lock (Submits)
        {
            Submits.Add(new SubmitCall(person, token, documentId, requestType, cardKey));
        }

        return Answer(ct);
    }

    private static IntakeFilingQuestion Filing(SubmitAsRequestWorld world)
    {
        var records = new RecordContainerResolver(world.Intake.Registry.Object, world.Dataverse.Object, NullLogger<RecordContainerResolver>.Instance);
        return new IntakeFilingQuestion(
            world.Dataverse.Object,
            new CommunicationContainerResolver(records, world.Intake.Registry.Object, NullLogger<CommunicationContainerResolver>.Instance),
            records, SecureChildShareWorld.ColumnProbe(), NullLogger<IntakeFilingQuestion>.Instance);
    }
}
