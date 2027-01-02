using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Ai;

/// <summary>
/// spaarkeai-mcp-bff-api-r2 task 032b: the Console's coded dispatch (<c>POST /api/ai/chat/sessions/{id}/dispatch</c> on a
/// <see cref="ActionKind.Coded"/> Binding) hands the coded workflow the session's server-held host record as
/// <see cref="CodedWorkflowContext.HostRecord"/>. The host comes from the session the server holds, never from the dispatch
/// args, so neither the caller nor the model can point a host-scoped workflow (the matter summary) at another record.
/// Hosting mirrors <see cref="DispatchSessionEndpointContractTests"/>: the real endpoint, orchestrator and coded-workflow
/// registry, with a recording <see cref="ICodedWorkflow"/> as the module-boundary double (ADR-038).
/// </summary>
public sealed class DispatchCodedHostRecordContractTests : IClassFixture<DispatchCodedHostRecordTestFixture>
{
    private const string SessionId = "22222222-3333-4444-5555-666666666666";
    private static readonly Guid MatterId = Guid.Parse("6d2b1f0e-4a77-4c1e-9b5a-1a2b3c4d5e6f");
    private static readonly Guid OtherMatterId = Guid.Parse("0f0f0f0f-1111-2222-3333-444444444444");

    private readonly DispatchCodedHostRecordTestFixture _fx;

    public DispatchCodedHostRecordContractTests(DispatchCodedHostRecordTestFixture fx) => _fx = fx;

    [Fact]
    public async Task CodedDispatch_OnAMatterHostedSession_PassesTheSessionHostAsHostRecord_NotTheArgs()
    {
        _fx.Reset(new ChatHostContext("sprk_matter", MatterId.ToString(), "Acme v. Globex"));

        var response = await _fx.DispatchAsync(new
        {
            bindingId = DispatchCodedHostRecordTestFixture.BindingId.ToString(),
            args = new { matterId = OtherMatterId.ToString(), entityType = "sprk_project", entityId = OtherMatterId.ToString() },
        }, SessionId);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("\"type\":\"complete\"");

        var context = _fx.Workflow.Contexts.Should().ContainSingle().Subject;
        context.HostRecord.Should().NotBeNull("the coded leg passes the session's host record to the workflow");
        context.HostRecord!.RecordId.Should().Be(MatterId, "the host is the session's server-held record, not an id in the args");
        context.HostRecord.IsEntityType("sprk_matter").Should().BeTrue();
        context.ArgumentsJson.Should().Contain(OtherMatterId.ToString(), "the args still reach the workflow verbatim, beside the host");
    }

    [Fact]
    public async Task CodedDispatch_OnAnUnhostedSession_PassesNoHostRecord_AndTheWorkflowStillRuns()
    {
        _fx.Reset(hostContext: null);

        var response = await _fx.DispatchAsync(
            new { bindingId = DispatchCodedHostRecordTestFixture.BindingId.ToString(), args = new { } }, SessionId);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("\"type\":\"complete\"");
        _fx.Workflow.Contexts.Should().ContainSingle().Which.HostRecord.Should().BeNull();
    }

    [Fact]
    public async Task CodedDispatch_OnAMatterTheCallerCannotRead_IsRefusedBeforeTheWorkflowRuns()
    {
        _fx.Reset(new ChatHostContext("sprk_matter", OtherMatterId.ToString()));

        var response = await _fx.DispatchAsync(
            new { bindingId = DispatchCodedHostRecordTestFixture.BindingId.ToString(), args = new { } }, SessionId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the chat-context check reads the host as the caller first");
        _fx.Workflow.Contexts.Should().BeEmpty();
    }

    // The orchestrator's mapping, for the shapes the endpoint's chat-context check refuses before dispatch (a non-GUID id)
    // and the ones a session can still carry (an empty id, no entity type).
    [Theory]
    [InlineData("sprk_matter", "not-a-guid")]
    [InlineData("sprk_matter", "00000000-0000-0000-0000-000000000000")]
    [InlineData("", "6d2b1f0e-4a77-4c1e-9b5a-1a2b3c4d5e6f")]
    public void ToCodedHostRecord_UnusableHost_IsNull(string entityType, string entityId) =>
        SessionDispatchOrchestrator.ToCodedHostRecord(new ChatHostContext(entityType, entityId)).Should().BeNull();

    [Fact]
    public void ToCodedHostRecord_NoHost_IsNull() =>
        SessionDispatchOrchestrator.ToCodedHostRecord(null).Should().BeNull();
}

/// <summary>
/// The access-data boundary behind the REAL <see cref="Spaarke.Core.Auth.AuthorizationService"/>: the caller may Read exactly
/// the records granted, and only with a bearer token (as the real caller-scoped read).
/// </summary>
public sealed class GrantingRecordAccessDataSource : Spaarke.Dataverse.IAccessDataSource
{
    private readonly HashSet<(string Set, Guid Id)> _readable = [];

    public void Clear() => _readable.Clear();

    public void GrantRead(string entitySet, Guid id) => _readable.Add((entitySet, id));

    public Task<Spaarke.Dataverse.AccessSnapshot> GetUserAccessAsync(
        string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default) =>
        Task.FromResult(new Spaarke.Dataverse.AccessSnapshot
        {
            UserId = userId,
            ResourceId = resourceId,
            AccessRights = Spaarke.Dataverse.AccessRights.None,
        });

    public Task<Spaarke.Dataverse.AccessSnapshot> GetRecordAccessAsync(
        string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default) =>
        Task.FromResult(new Spaarke.Dataverse.AccessSnapshot
        {
            UserId = userId,
            ResourceId = recordId.ToString(),
            AccessRights = !string.IsNullOrEmpty(userAccessToken) && _readable.Contains((entitySetName, recordId))
                ? Spaarke.Dataverse.AccessRights.Read
                : Spaarke.Dataverse.AccessRights.None,
        });
}

/// <summary>Records every <see cref="CodedWorkflowContext"/> it is invoked with and returns a fixed sum-chat-v1 object.</summary>
public sealed class RecordingHostCodedWorkflow : ICodedWorkflow
{
    public const string ClassRef = "RecordingHostCodedWorkflow";

    private readonly List<CodedWorkflowContext> _contexts = [];

    public string WorkflowClassRef => ClassRef;

    public bool OnlyReads => true;

    public IReadOnlyList<CodedWorkflowContext> Contexts
    {
        get
        {
            lock (_contexts)
            {
                return _contexts.ToList();
            }
        }
    }

    public void Clear()
    {
        lock (_contexts)
        {
            _contexts.Clear();
        }
    }

    public Task<object?> ExecuteAsync(CodedWorkflowContext context, CancellationToken cancellationToken)
    {
        lock (_contexts)
        {
            _contexts.Add(context);
        }

        return Task.FromResult<object?>(new
        {
            tldr = new[] { "Recorded" },
            summary = "Recorded.",
            keywords = "recorded",
            entities = new { organizations = Array.Empty<string>(), persons = Array.Empty<string>() },
        });
    }
}

/// <summary>
/// Minimal host for <see cref="DispatchCodedHostRecordContractTests"/>: the dispatch endpoint over the real orchestrator,
/// the real <see cref="CodedWorkflowRegistry"/> holding <see cref="RecordingHostCodedWorkflow"/>, and the real (recorded)
/// output router. Copied from <see cref="DispatchSessionEndpointTestFixture"/>; the prompted-path doubles stay only because
/// the orchestrator's constructor needs them.
/// </summary>
public sealed class DispatchCodedHostRecordTestFixture : IAsyncLifetime, IDisposable
{
    internal static readonly Guid BindingId = Guid.Parse("03203203-0b00-4000-8000-000000000001");
    internal static readonly Guid ActionId = Guid.Parse("03203203-0b00-4000-8000-000000000002");

    public TestableChatSessionManager Sessions { get; } = new();
    public Mock<IConsumerRoutingService> Routing { get; } = new();
    public Mock<IScopeResolverService> Scope { get; } = new();
    public RecordingHostCodedWorkflow Workflow { get; } = new();
    public GrantingRecordAccessDataSource Access { get; } = new();

    /// <summary>The one matter the caller may Read.</summary>
    internal static readonly Guid ReadableMatterId = Guid.Parse("6d2b1f0e-4a77-4c1e-9b5a-1a2b3c4d5e6f");

    private WebApplication? _app;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();

        builder.Services
            .AddSingleton(new SummarizeFakeAuthOptions(includeTid: true))
            .AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = SummarizeFakeAuthHandler.SchemeName;
                o.DefaultChallengeScheme = SummarizeFakeAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, SummarizeFakeAuthHandler>(SummarizeFakeAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(opt => opt.AddPolicy("ai-context",
            _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("ai-context-test")));

        builder.Services.AddSingleton(new Mock<IAiAuthorizationService>().Object);
        // The chat-context check reads a record host as the caller through the REAL AuthorizationService.
        builder.Services.AddSingleton<Spaarke.Dataverse.IAccessDataSource>(Access);
        builder.Services.AddScoped<Spaarke.Core.Auth.AuthorizationService>();
        builder.Services.AddSingleton<ChatSessionManager>(Sessions);
        builder.Services.AddSingleton(Routing.Object);
        builder.Services.AddSingleton(Scope.Object);
        builder.Services.AddSingleton(new Mock<ISessionFileTextSource>().Object);
        builder.Services.AddSingleton<IOpenAiClient>(new StubOpenAiClient());
        builder.Services.AddSingleton<PromptSchemaRenderer>();
        builder.Services.AddSingleton<IActionRunner, ActionRunner>();
        builder.Services.AddSingleton<Sprk.Bff.Api.Services.Ai.Context.IContextBinder, Sprk.Bff.Api.Services.Ai.Context.ContextBinder>();
        builder.Services.AddSingleton<IOutputRouter>(new RecordingOutputRouter(Sessions));
        builder.Services.AddSingleton(sp => new PendingPlanManager(
            new Sprk.Bff.Api.Tests.Infrastructure.Cache.InMemoryTenantCache(),
            Sessions,
            sp.GetRequiredService<ILogger<PendingPlanManager>>()));
        builder.Services.AddSingleton<Sprk.Bff.Api.Telemetry.AiTelemetry>();

        // The real registry over the one recording workflow: the coded leg resolves it by the Binding's workflow class.
        builder.Services.AddSingleton<ICodedWorkflow>(Workflow);
        builder.Services.AddScoped<ICodedWorkflowRegistry, CodedWorkflowRegistry>();
        builder.Services.AddScoped(_ => FakeFileCheck.SentTextsUnchecked);
        builder.Services.AddScoped<SessionDispatchOrchestrator>();

        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.UseRateLimiter();
        _app.MapDispatchSessionEndpoint();
        await _app.StartAsync();
    }

    public Task DisposeAsync() => _app?.StopAsync() ?? Task.CompletedTask;

    public void Dispose() => _app?.DisposeAsync().AsTask().GetAwaiter().GetResult();

    public void Reset(ChatHostContext? hostContext)
    {
        Workflow.Clear();
        Access.Clear();
        Access.GrantRead("sprk_matters", ReadableMatterId);
        Routing.Reset();
        Scope.Reset();

        Routing
            .Setup(c => c.GetBindingByIdAsync(BindingId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Binding
            {
                BindingId = BindingId,
                ConsumerType = "coded-host-record-test",
                ConsumerCode = "default",
                Environment = "*",
                ActionId = ActionId,
                ActionKind = ActionKind.Coded,
                WorkflowClass = RecordingHostCodedWorkflow.ClassRef,
                Disposition = BindingDisposition.Informational,
            });
        // The Action is resolved (for logging and identity) before the kind branch; any row suffices.
        Scope
            .Setup(s => s.GetActionAsync(ActionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnalysisAction { Id = ActionId, Name = "Coded Host Action", SystemPrompt = "n/a", OutputSchemaJson = "{}" });

        Sessions.Session = new ChatSession(
            SessionId: "22222222-3333-4444-5555-666666666666",
            TenantId: "00000000-0000-0000-0000-000000000abc",
            DocumentId: null,
            PlaybookId: null,
            CreatedAt: DateTimeOffset.UtcNow,
            LastActivity: DateTimeOffset.UtcNow,
            Messages: Array.Empty<ChatMessage>(),
            HostContext: hostContext,
            AdditionalDocumentIds: null,
            UploadedFiles: Array.Empty<ChatSessionFile>())
        { OwnerOid = TestSessionOwner.Oid };
    }

    public Task<HttpResponseMessage> DispatchAsync(object body, string sessionId)
    {
        _app!.Services.GetRequiredService<SummarizeFakeAuthOptions>().IncludeTid = true;
        var client = _app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "fake-token");
        return client.PostAsJsonAsync($"/api/ai/chat/sessions/{sessionId}/dispatch", body);
    }
}
