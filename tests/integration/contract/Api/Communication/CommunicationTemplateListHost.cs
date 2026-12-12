using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Delivery;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Tests.Api.Communication;

/// <summary>
/// Ontology task 189 (#3806): the REAL BFF over <see cref="CommunicationRecordAuthorizationHost"/>'s configuration, with
/// the boundaries the template list and the AI draft could reach replaced so every Dataverse read is observable:
/// <list type="bullet">
///   <item>the caller resolver is the REAL <see cref="CallerSystemUserResolver"/> over an
///   <see cref="ISystemUserIdentityResolver"/> double (so the WorkforceHome refusal is the production code's);</item>
///   <item>the impersonated read is <see cref="ScriptedTemplateQuery"/>, which records every query;</item>
///   <item>every APP-ONLY Dataverse client (the SDK entity service, the communication data service, the template service,
///   <see cref="IDataverseService"/>), the delegated user client and the impersonated record-write boundary are STRICT
///   mocks with no setups: any call throws, and the tests also verify none was made (uac-r2 change 4).</item>
/// </list>
/// Requests authenticate through <see cref="TemplateListTestAuthHandler"/>: a workforce caller by default, or, with
/// <see cref="WorkforceHomeHeader"/>, an identity whose authentication type is <see cref="AuthSchemes.WorkforceHome"/> —
/// the shape a customer home-directory token produces (ADR-028 A9).
/// </summary>
public sealed class CommunicationTemplateListHost : IDisposable
{
    public const string WorkforceHomeHeader = "X-Test-WorkforceHome";
    public const string CallerOid = "0a1b2c3d-0000-4000-8000-000000000189";

    /// <summary>A synthetic customer directory id (not any real tenant).</summary>
    public const string CustomerTenantId = "c0189000-0000-4000-8000-000000000001";

    public static readonly Guid CallerSystemUserId = Guid.Parse("18918918-9189-4189-8918-918918918918");

    private readonly CommunicationRecordAuthorizationHost _base = new();
    private WebApplicationFactory<Program>? _factory;

    public ScriptedTemplateQuery Query { get; } = new();
    public Mock<ISystemUserIdentityResolver> Identity { get; } = new();
    public Mock<IGenericEntityService> AppOnlyEntities { get; } = new(MockBehavior.Strict);
    public Mock<ICommunicationDataverseService> AppOnlyCommunicationData { get; } = new(MockBehavior.Strict);
    public Mock<IEmailTemplateService> AppOnlyTemplates { get; } = new(MockBehavior.Strict);
    public Mock<IDataverseService> AppOnlyDataverse { get; } = new(MockBehavior.Strict);
    public Mock<IAppOnlyCommunicationQuery> AppOnlyCommunicationQuery { get; } = new(MockBehavior.Strict);
    public Mock<IDataverseUserClient> DelegatedUserClient { get; } = new(MockBehavior.Strict);
    public Mock<IFieldMappingDataverseService> ImpersonatedWrites { get; } = new(MockBehavior.Strict);
    public RecordingDraftAi DraftAi { get; } = new();

    /// <summary>Every log entry the BFF wrote since the last <see cref="Reset"/> (level, message).</summary>
    public TemplateListLogProvider Logs { get; } = new();

    /// <summary>The caller resolves to <see cref="CallerSystemUserId"/>; nothing is listed; every strict mock is fresh.</summary>
    public void Reset()
    {
        Query.Reset();
        DraftAi.Reset();
        Identity.Reset();
        Identity.Setup(i => i.ResolveSystemUserIdAsync(CallerOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserId);
        AppOnlyEntities.Reset();
        AppOnlyCommunicationData.Reset();
        AppOnlyTemplates.Reset();
        AppOnlyDataverse.Reset();
        AppOnlyCommunicationQuery.Reset();
        DelegatedUserClient.Reset();
        ImpersonatedWrites.Reset();
        Logs.Clear();
    }

    /// <summary>Asserts no app-only, delegated or impersonated-write Dataverse client was called.</summary>
    public void VerifyNoAppOnlyOrDelegatedCall()
    {
        AppOnlyEntities.VerifyNoOtherCalls();
        AppOnlyCommunicationData.VerifyNoOtherCalls();
        AppOnlyTemplates.VerifyNoOtherCalls();
        AppOnlyDataverse.VerifyNoOtherCalls();
        AppOnlyCommunicationQuery.VerifyNoOtherCalls();
        DelegatedUserClient.VerifyNoOtherCalls();
        ImpersonatedWrites.VerifyNoOtherCalls();
    }

    public HttpClient CreateClient() => Factory.CreateClient();

    /// <summary>The <see cref="IAppOnlyCommunicationQuery"/> the running app resolves (proves the strict mock is the registered one).</summary>
    public IAppOnlyCommunicationQuery ResolveAppOnlyCommunicationQuery()
    {
        using var scope = Factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IAppOnlyCommunicationQuery>();
    }

    private WebApplicationFactory<Program> Factory => _factory ??= _base.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, TemplateListTestAuthHandler>(TemplateListTestAuthHandler.SchemeName, _ => { });
            services.PostConfigure<AuthenticationOptions>(o =>
            {
                o.DefaultAuthenticateScheme = TemplateListTestAuthHandler.SchemeName;
                o.DefaultChallengeScheme = TemplateListTestAuthHandler.SchemeName;
            });

            services.RemoveAll<ICallerSystemUserResolver>();
            services.AddScoped<ICallerSystemUserResolver>(_ =>
                new CallerSystemUserResolver(Identity.Object, NullLogger<CallerSystemUserResolver>.Instance));
            services.RemoveAll<ISystemUserIdentityResolver>();
            services.AddSingleton(Identity.Object);
            services.RemoveAll<IImpersonatedCommunicationQuery>();
            services.AddSingleton<IImpersonatedCommunicationQuery>(Query);
            services.RemoveAll<IEmailDraftAi>();
            services.AddSingleton<IEmailDraftAi>(DraftAi);

            services.RemoveAll<IGenericEntityService>();
            services.AddSingleton(AppOnlyEntities.Object);
            services.RemoveAll<ICommunicationDataverseService>();
            services.AddSingleton(AppOnlyCommunicationData.Object);
            services.RemoveAll<IEmailTemplateService>();
            services.AddSingleton(AppOnlyTemplates.Object);
            services.RemoveAll<IDataverseService>();
            services.AddSingleton(AppOnlyDataverse.Object);
            services.RemoveAll<IAppOnlyCommunicationQuery>();
            services.AddSingleton(AppOnlyCommunicationQuery.Object);
            services.RemoveAll<IDataverseUserClient>();
            services.AddSingleton(DelegatedUserClient.Object);
            services.AddLogging(logging => logging.AddProvider(Logs));
            services.RemoveAll<IFieldMappingDataverseService>();
            services.AddSingleton(ImpersonatedWrites.Object);
        }));

    public void Dispose()
    {
        _factory?.Dispose();
        _base.Dispose();
    }
}

/// <summary>
/// Authenticates every request as one workforce caller (tid + oid). With <see cref="CommunicationTemplateListHost.WorkforceHomeHeader"/>
/// the identity's authentication type is <see cref="AuthSchemes.WorkforceHome"/> and its tid a customer directory: what the
/// WorkforceHome JwtBearer scheme produces for a customer home-directory token (ADR-028 A9).
/// </summary>
internal sealed class TemplateListTestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "TemplateListTest";

    public TemplateListTestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : base(options, logger, encoder) { }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var home = Request.Headers.ContainsKey(CommunicationTemplateListHost.WorkforceHomeHeader);
        var claims = new List<Claim>
        {
            new("tid", home ? CommunicationTemplateListHost.CustomerTenantId : "test-tenant-id"),
            new("oid", CommunicationTemplateListHost.CallerOid),
            new("scp", "user_impersonation"),
        };

        var identity = new ClaimsIdentity(claims, home ? AuthSchemes.WorkforceHome : SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

/// <summary>
/// <see cref="IImpersonatedCommunicationQuery"/> that answers every query with <see cref="Rows"/> (or throws
/// <see cref="Fault"/>) and records each call with the caller it impersonated.
/// </summary>
public sealed class ScriptedTemplateQuery : IImpersonatedCommunicationQuery
{
    public List<(string Set, string? OData, Guid Caller)> Calls { get; } = new();

    public List<Dictionary<string, JsonElement>> Rows { get; } = new();

    public Exception? Fault { get; set; }

    public void Reset()
    {
        Calls.Clear();
        Rows.Clear();
        Fault = null;
    }

    /// <summary>Adds one <c>template</c> row as Dataverse returns it (<paramref name="json"/> is the row's columns).</summary>
    public void Add(string json) => Rows.Add(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!);

    public Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(
        string entitySetName, string? odataQuery, Guid callerSystemUserId, CancellationToken ct)
    {
        Calls.Add((entitySetName, odataQuery, callerSystemUserId));
        if (Fault is not null)
        {
            return Task.FromException<IReadOnlyList<Dictionary<string, JsonElement>>>(Fault);
        }

        return Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>(Rows.ToArray());
    }
}

/// <summary>Records every log entry (level and rendered message) so a test can assert the level an operator would see.</summary>
public sealed class TemplateListLogProvider : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Message)> Entries => _entries.ToArray();

    public void Clear() => _entries.Clear();

    public ILogger CreateLogger(string categoryName) => new TemplateListLog(_entries);

    public void Dispose() { }

    private sealed class TemplateListLog : ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(LogLevel, string)> _sink;

        public TemplateListLog(System.Collections.Concurrent.ConcurrentQueue<(LogLevel, string)> sink) => _sink = sink;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _sink.Enqueue((logLevel, formatter(state, exception)));
    }
}

/// <summary>The AI draft facade, answering a fixed text and recording each request (no model, no Dataverse).</summary>
public sealed class RecordingDraftAi : IEmailDraftAi
{
    public List<EmailDraftAiRequest> Requests { get; } = new();

    public void Reset() => Requests.Clear();

    public Task<string?> DraftAsync(EmailDraftAiRequest request, CancellationToken ct = default)
    {
        Requests.Add(request);
        return Task.FromResult<string?>("Thanks for the update. I will review the draft and reply by Friday.");
    }
}
