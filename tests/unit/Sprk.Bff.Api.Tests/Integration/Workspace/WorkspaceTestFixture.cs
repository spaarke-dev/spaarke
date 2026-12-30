using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Workspace;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

namespace Sprk.Bff.Api.Tests.Integration.Workspace;

/// <summary>
/// Constants used by workspace integration tests for known test identity values.
/// </summary>
public static class WorkspaceTestConstants
{
    /// <summary>The Entra ID object ID claim used by the WorkspaceAuthorizationFilter.</summary>
    public const string TestUserId = "test-user-00000000-0000-0000-0000-000000000001";

    /// <summary>
    /// The Dataverse <c>systemuserid</c> that <see cref="TestUserId"/> resolves to — the value
    /// <c>ownerid</c> actually holds.
    /// </summary>
    /// <remarks>
    /// <b>This MUST stay different from <see cref="TestUserId"/>.</b> An Entra oid and a Dataverse
    /// systemuserid are separate identifiers for the same person, and code that confuses them fails
    /// only in environments where they differ — i.e. every real one. Fixtures that issue a single
    /// value for both make that entire bug class untestable, which is precisely how the 2026-08-26
    /// authorization defect survived a green suite. Keep them divergent.
    /// </remarks>
    public const string TestSystemUserId = "9f2c1b7e-4d8a-4a6f-9c3e-5b1d0e7a2f48";

    /// <summary>Test bearer token value for fake authentication header.</summary>
    public const string TestBearerToken = "workspace-test-token";

    /// <summary>
    /// The Entra <c>tid</c> claim the fake principal carries. Added by <c>spaarkeai-compose-r8</c>
    /// task 059: a real Entra access token ALWAYS carries <c>tid</c>, so a fake principal without one
    /// was a non-contract fixture (per <c>docs/procedures/test-fixture-contracts.md</c>). Tests
    /// compensated by sending an <c>X-Tenant-Id</c> header, which kept the spoofable fallback alive
    /// as the only exercised tenant path — the fixture gap was, in effect, holding the hole open.
    /// </summary>
    public const string TestTenantId = "test-tenant-001";
}

/// <summary>
/// Shared WebApplicationFactory for workspace integration tests.
/// Bootstraps the full BFF API in-process with:
///   - All external dependencies replaced by in-memory or no-op fakes.
///   - MemoryDistributedCache replacing Redis (ADR-009: Redis-first in prod; in-memory for tests).
///   - A fake JWT authentication handler that injects a known user identity.
///   - Workspace services registered as normal (PriorityScoringService, EffortScoringService, etc.).
///
/// Implements IClassFixture so the factory is reused across tests in the same class,
/// reducing startup overhead for the full Minimal API pipeline.
/// </summary>
public class WorkspaceTestFixture : WebApplicationFactory<Program>
{
    // -- Shared-host mode (bff-test-host-sharing-r1 task 033) ----------------------------------------------------------------
    // Off unless a derived fixture's constructor calls EnableSharedHost; then the host is built once for a test class and the
    // state below is reset before every test. Without it, nothing here changes what the host registers.

    private SharedHostFixture? _sharedHost;
    private ResettableDistributedCache? _distributedCache;
    private IServiceProvider? _hostServices;

    /// <summary>
    /// Shared-host mode: registers with <paramref name="sharedHost"/> the resets of what a test writes to this host, so one host
    /// serves every test of a class. Call it from the derived constructor, before the host is built (the first
    /// <c>CreateClient()</c>).
    /// </summary>
    /// <remarks>
    /// <para>Reset before every test (<see cref="SharedHostFixture.BeginTest"/>): <c>IDistributedCache</c> and <c>IMemoryCache</c>
    /// are emptied (the workspace services cache the portfolio and the briefing under the caller's identity, so a later test must
    /// not read what an earlier one cached).</para>
    /// <para><b>Each test is a new caller.</b> The per-user rate limiters ("ai-stream" 10/min with a queue of 2, "ai-context") are
    /// partitioned by the caller's oid and live as long as the host. A per-test host started every test with empty limiters; one
    /// shared host would pile every request of the class into one partition (13 "ai-stream" requests in a class whose hosts saw
    /// at most 7: the 11th queues for about a minute and the 14th is a 429). So the reset also gives <see cref="FakeAuthHandler"/>
    /// a new oid, which is a new partition. The Dataverse identity double resolves any non-blank oid to the same systemuserid and
    /// the caches are emptied above, so nothing else is keyed by the oid.</para>
    /// <para>The Dataverse and identity doubles this fixture registers hold no other per-test state.</para>
    /// <para>A derived fixture that is not a shared host never calls this; its host, its per-test constructor and its fixed
    /// <see cref="WorkspaceTestConstants.TestUserId"/> are unchanged.</para>
    /// </remarks>
    protected void EnableSharedHost(SharedHostFixture sharedHost)
    {
        _sharedHost = sharedHost;
        _callerOid = new FakeCallerOid();
        sharedHost.Register(() => _distributedCache?.Reset());
        sharedHost.Register(() => (_hostServices?.GetService<IMemoryCache>() as MemoryCache)?.Clear());
        sharedHost.Register(_callerOid.NewCaller);
    }

    // Shared-host mode only: the oid FakeAuthHandler issues, new for every test (EnableSharedHost). Null = the fixed TestUserId.
    private FakeCallerOid? _callerOid;

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Provide all configuration required by Program.cs validators BEFORE the host builds.
        builder.ConfigureHostConfiguration(config =>
        {
            var settings = new Dictionary<string, string?>
            {
                // Service Bus (required by ServiceBusOptions and ServiceBusClient registration)
                ["ConnectionStrings:ServiceBus"] = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=dGVzdA==",

                // CORS
                ["Cors:AllowedOrigins:0"] = "https://localhost:5173",

                // Azure AD / UAMI identity
                ["UAMI_CLIENT_ID"] = "test-client-id",
                ["TENANT_ID"] = "test-tenant-id",
                ["API_APP_ID"] = "test-app-id",
                ["API_CLIENT_SECRET"] = "test-secret",

                // AzureAd section — required by AddMicrosoftIdentityWebApi
                ["AzureAd:Instance"] = "https://login.microsoftonline.com/",
                ["AzureAd:TenantId"] = "test-tenant-id",
                ["AzureAd:ClientId"] = "test-app-id",
                ["AzureAd:Audience"] = "api://test-app-id",

                // Graph options (GraphOptions validator)
                ["Graph:TenantId"] = "test-tenant-id",
                ["Graph:ClientId"] = "test-client-id",
                ["Graph:ClientSecret"] = "test-client-secret",
                ["Graph:ManagedIdentity:Enabled"] = "false",
                ["Graph:Scopes:0"] = "https://graph.microsoft.com/.default",

                // Dataverse options (DataverseOptions validator)
                ["Dataverse:EnvironmentUrl"] = "https://test.crm.dynamics.com",
                ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
                ["Dataverse:ClientId"] = "test-client-id",
                ["Dataverse:ClientSecret"] = "test-client-secret",
                ["Dataverse:TenantId"] = "test-tenant-id",

                // ServiceBus options (ServiceBusOptions validator)
                ["ServiceBus:ConnectionString"] = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=dGVzdA==",
                ["ServiceBus:QueueName"] = "sdap-jobs",

                // Redis — disabled so Program.cs uses AddDistributedMemoryCache
                ["Redis:Enabled"] = "false",
                // spaarke-redis-cache-remediation-r1 task 003 (FR-02): opt into in-memory fallback for tests.
                ["Redis:AllowInMemoryFallback"] = "true",

                // Document Intelligence — enabled so all AI services register
                ["DocumentIntelligence:Enabled"] = "true",
                ["DocumentIntelligence:OpenAiEndpoint"] = "https://test.openai.azure.com/",
                ["DocumentIntelligence:OpenAiKey"] = "test-key",
                ["DocumentIntelligence:OpenAiDeployment"] = "gpt-4o",

                // Analysis — enabled so all AI-dependent endpoints can be mapped
                ["Analysis:Enabled"] = "true",

                // AI Search (required for IRagService)
                ["DocumentIntelligence:AiSearchEndpoint"] = "https://test.search.windows.net",
                ["DocumentIntelligence:AiSearchKey"] = "test-search-key",

                // AzureOpenAI options (required by AiModule for IChatClient)
                ["AzureOpenAI:Endpoint"] = "https://test.openai.azure.com/",
                ["AzureOpenAI:ChatModelName"] = "gpt-4o",

                // Record Matching
                ["DocumentIntelligence:RecordMatchingEnabled"] = "true",

                // AiSearchResilienceOptions defaults (ValidateDataAnnotations)
                ["AiSearchResilience:MaxRetryAttempts"] = "3",
                ["AiSearchResilience:CircuitBreakerFailureThreshold"] = "5",
                ["AiSearchResilience:CircuitBreakerDuration"] = "00:00:30",

                // GraphResilienceOptions defaults
                ["GraphResilience:MaxRetryAttempts"] = "3",
                ["GraphResilience:RetryDelay"] = "00:00:01",
                ["GraphResilience:CircuitBreakerFailureThreshold"] = "5",
                ["GraphResilience:CircuitBreakerDuration"] = "00:00:30",

                // ModelSelectorOptions — all required fields with defaults
                ["ModelSelector:IntentClassification"] = "gpt-4o-mini",
                ["ModelSelector:PlanGeneration"] = "o1-mini",
                ["ModelSelector:NodeGeneration"] = "gpt-4o",
                ["ModelSelector:ClarificationGeneration"] = "gpt-4o-mini",
                ["ModelSelector:AnalysisGeneration"] = "gpt-4o",
                ["ModelSelector:ExtractionGeneration"] = "gpt-4o-mini",
                ["ModelSelector:EmbeddingGeneration"] = "text-embedding-3-large",
                ["ModelSelector:FallbackGeneration"] = "gpt-4o",

                // SpeAdmin options (required by SpeAdminModule — added to Program.cs)
                ["SpeAdmin:KeyVaultUri"] = "https://test.vault.azure.net/",

                // ManagedIdentity options (required by DataverseWebApiClient in SpeAdminModule)
                ["ManagedIdentity:ClientId"] = "test-managed-identity-client-id",

                // ---------------------------------------------------------------
                // Wave 2.4 task 060 — mirror CustomWebAppFactory Wave 1.3 additions
                // (CosmosPersistence + AgentService keys). Root-cause fix: all 54
                // Workspace.* failures are a single startup-config gap — the
                // shared fixture must satisfy AiPersistenceModule + AgentService
                // validators, identical to what task 018 added to CustomWebAppFactory.
                // No production change; test-fixture parity only.
                // ---------------------------------------------------------------
                // CosmosPersistence — required by AiPersistenceModule registration
                ["CosmosPersistence:Endpoint"] = "https://test.documents.azure.com:443/",
                ["CosmosPersistence:DatabaseName"] = "spaarke-ai-test",

                // AgentService — kill-switch OFF (ADR-018) so Foundry agent not exercised
                ["AgentService:Enabled"] = "false",
                ["AgentService:Endpoint"] = "https://test.services.ai.azure.com/api/projects/test-project",
                ["AgentService:AgentId"] = "test-agent-id",
                ["AgentService:MaxConcurrency"] = "4",
                ["AgentService:ThreadCacheExpiryMinutes"] = "60",
            };
            config.AddInMemoryCollection(settings);
        });

        // A shared host is built once. WithWebHostBuilder on it would run CreateHost/ConfigureWebHost again on this instance
        // and repoint the caches the reset clears; vary the configuration with a fixture of its own instead.
        if (_sharedHost is not null && _hostServices is not null)
        {
            throw new InvalidOperationException(
                $"{GetType().Name} is a shared host and is built once; use a separate fixture instead of WithWebHostBuilder.");
        }

        var host = base.CreateHost(builder);
        _hostServices = host.Services; // shared-host mode clears its IMemoryCache between tests
        return host;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // spaarke-redis-cache-remediation-r1 task 003 (FR-02): switch to Development for in-memory
        // cache fallback; disable ValidateScopes to preserve pre-existing test behavior.
        builder.UseEnvironment("Development");
        builder.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = false;
            options.ValidateOnBuild = false;
        });

        builder.ConfigureTestServices(services =>
        {
            // Task 188 r3 slice B: the internal document routes' narrowing is not under test here (see DocumentRouteExternalNarrowingTests).
            Sprk.Bff.Api.Tests.TestInfrastructure.AllVisibleDocumentNarrowing.UseAllVisibleDocumentNarrowing(services);

            // Test hosts must not authenticate for real — see TestTokenCredential.
            services.UseStubTokenCredential();

            // ---------------------------------------------------------------
            // CACHE: Replace Redis with MemoryDistributedCache for deterministic
            // caching behavior (ADR-009: Redis-first in production).
            // ---------------------------------------------------------------
            var cacheDescriptor = services.SingleOrDefault(
                d => d.ServiceType == typeof(IDistributedCache));
            if (cacheDescriptor != null)
                services.Remove(cacheDescriptor);

            services.AddSingleton<IDistributedCache, MemoryDistributedCache>();
            services.AddSingleton<IMemoryCache, MemoryCache>(sp =>
                new MemoryCache(Options.Create(new MemoryCacheOptions())));

            // Shared-host mode: the same in-memory distributed cache, but one the fixture can empty between tests
            // (EnableSharedHost).
            if (_sharedHost is not null)
            {
                _distributedCache = new ResettableDistributedCache();
                services.RemoveAll<IDistributedCache>();
                services.AddSingleton<IDistributedCache>(_distributedCache);
            }

            // ---------------------------------------------------------------
            // AUTHENTICATION: Replace JWT/OIDC with a fake handler that
            // injects a known test identity. This satisfies RequireAuthorization()
            // and WorkspaceAuthorizationFilter (which reads the "oid" claim).
            // ---------------------------------------------------------------
            if (_callerOid is not null)
            {
                services.AddSingleton(_callerOid);
            }

            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = FakeAuthHandler.SchemeName;
                options.DefaultChallengeScheme = FakeAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, FakeAuthHandler>(
                FakeAuthHandler.SchemeName, _ => { });

            // ---------------------------------------------------------------
            // HOSTED SERVICES: Remove background workers that depend on
            // AI services not registered when DocumentIntelligence is disabled.
            // ---------------------------------------------------------------
            services.RemoveAll<IHostedService>();

            // ---------------------------------------------------------------
            // DATAVERSE: Mock to avoid real connection in tests.
            // ---------------------------------------------------------------
            var dataverseServiceMock = new Mock<IDataverseService>();
            dataverseServiceMock.Setup(d => d.TestConnectionAsync()).ReturnsAsync(true);

            // PortfolioService calls RetrieveMultipleAsync for matter queries.
            // Return 3 test matters matching assertions in WorkspaceEndpointsTests.
            var matterA = new Microsoft.Xrm.Sdk.Entity("sprk_matter", Guid.NewGuid());
            matterA["sprk_name"] = "Matter A";
            matterA["sprk_totalspend"] = new Microsoft.Xrm.Sdk.Money(125_000m);
            matterA["sprk_totalbudget"] = new Microsoft.Xrm.Sdk.Money(150_000m);
            matterA["sprk_overdueeventcount"] = 0;
            matterA["statecode"] = new Microsoft.Xrm.Sdk.OptionSetValue(0);

            var matterB = new Microsoft.Xrm.Sdk.Entity("sprk_matter", Guid.NewGuid());
            matterB["sprk_name"] = "Matter B (at risk)";
            matterB["sprk_totalspend"] = new Microsoft.Xrm.Sdk.Money(92_000m);
            matterB["sprk_totalbudget"] = new Microsoft.Xrm.Sdk.Money(80_000m);
            matterB["sprk_overdueeventcount"] = 2;
            matterB["statecode"] = new Microsoft.Xrm.Sdk.OptionSetValue(0);

            var matterC = new Microsoft.Xrm.Sdk.Entity("sprk_matter", Guid.NewGuid());
            matterC["sprk_name"] = "Matter C";
            matterC["sprk_totalspend"] = new Microsoft.Xrm.Sdk.Money(40_000m);
            matterC["sprk_totalbudget"] = new Microsoft.Xrm.Sdk.Money(60_000m);
            matterC["sprk_overdueeventcount"] = 0;
            matterC["statecode"] = new Microsoft.Xrm.Sdk.OptionSetValue(0);

            var entityCollection = new Microsoft.Xrm.Sdk.EntityCollection(
                new List<Microsoft.Xrm.Sdk.Entity> { matterA, matterB, matterC });
            dataverseServiceMock
                .Setup(d => d.RetrieveMultipleAsync(
                    It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(entityCollection);

            // RetrieveAsync for AI summary entity description (event/matter/project).
            dataverseServiceMock
                .Setup(d => d.RetrieveAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(),
                    It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("sprk_entity", Guid.NewGuid()));

            // GetDocumentAsync for AI summary on sprk_document entity type.
            dataverseServiceMock
                .Setup(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Spaarke.Dataverse.DocumentEntity
                {
                    Id = Guid.NewGuid().ToString(),
                    Name = "Test Document",
                    FileName = "test.pdf",
                    ContainerId = Guid.NewGuid().ToString()
                });

            services.RemoveAll<IDataverseService>();
            services.AddSingleton(dataverseServiceMock.Object);

            // PortfolioService now translates the caller's Entra oid into the Dataverse systemuserid
            // that `ownerid` actually holds, and fails CLOSED when the caller cannot be resolved —
            // deliberately, because the previous behaviour was to DROP the ownership filter and return
            // every active matter in the org to any caller. The mocked IDataverseService above answers
            // matter queries, not systemuser lookups, so without this the real resolver returns null and
            // these tests would assert against an empty portfolio (passing for the wrong reason).
            services.RemoveAll<ISystemUserIdentityResolver>();
            services.AddSingleton<ISystemUserIdentityResolver>(
                new FixtureSystemUserIdentityResolver(WorkspaceTestConstants.TestSystemUserId));

            // unified-access-control-r2 task 152 (verifier round 1 item 5): PortfolioService selects the matters FOR the
            // caller through the people-targeting surface and reads them AS THE CALLER (IImpersonatedCommunicationQuery)
            // — no app-only query any more. The same three matters the IDataverseService mock above describes are served
            // through those two seams, for the fixture's systemuserid only.
            var matters = new[]
            {
                (Id: Guid.NewGuid(), Name: "Matter A", Spend: 125_000m, Budget: 150_000m, Overdue: 0),
                (Id: Guid.NewGuid(), Name: "Matter B (at risk)", Spend: 92_000m, Budget: 80_000m, Overdue: 2),
                (Id: Guid.NewGuid(), Name: "Matter C", Spend: 40_000m, Budget: 60_000m, Overdue: 0),
            };
            var systemUserId = Guid.Parse(WorkspaceTestConstants.TestSystemUserId);
            var resolverMock = new Mock<Sprk.Bff.Api.Services.Ai.Membership.IMembershipResolverService>();
            resolverMock
                .Setup(r => r.ResolveAsync(
                    It.IsAny<Guid>(), It.IsAny<string>(),
                    It.IsAny<Sprk.Bff.Api.Services.Ai.Membership.MembershipResolveOptions?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid user, string entity, Sprk.Bff.Api.Services.Ai.Membership.MembershipResolveOptions? _, CancellationToken _) =>
                {
                    var ids = user == systemUserId && entity == "sprk_matter"
                        ? matters.Select(m => m.Id).ToArray()
                        : Array.Empty<Guid>();
                    return new Sprk.Bff.Api.Services.Ai.Membership.Models.MembershipResponse(
                        EntityType: entity,
                        PersonIdentity: new Sprk.Bff.Api.Services.Ai.Membership.Models.PersonIdentity(user),
                        Ids: ids,
                        ByRole: new Dictionary<string, IReadOnlyList<Guid>>(),
                        Count: ids.Length,
                        CacheExpiresAt: DateTimeOffset.UtcNow.AddMinutes(5));
                });
            services.RemoveAll<Sprk.Bff.Api.Services.Ai.Membership.IMembershipResolverService>();
            services.AddSingleton(resolverMock.Object);

            var callerQueryMock = new Mock<Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery>();
            callerQueryMock
                .Setup(q => q.QueryAsync(It.IsAny<string>(), It.IsAny<string?>(), systemUserId, It.IsAny<CancellationToken>()))
                .ReturnsAsync((string set, string? query, Guid _, CancellationToken _) =>
                {
                    var named = matters.Where(m => (query ?? string.Empty).Contains(m.Id.ToString("D"), StringComparison.OrdinalIgnoreCase));
                    IEnumerable<Dictionary<string, object?>> rows = set == "sprk_matters"
                        ? named.Select(m => new Dictionary<string, object?>
                        {
                            ["sprk_matterid"] = m.Id.ToString("D"),
                            ["sprk_mattername"] = m.Name,
                            ["sprk_totalspendtodate"] = m.Spend,
                            ["sprk_totalbudget"] = m.Budget,
                        })
                        : named.SelectMany(m => Enumerable.Range(0, m.Overdue).Select(_ => new Dictionary<string, object?>
                        {
                            ["sprk_eventid"] = Guid.NewGuid().ToString("D"),
                            ["_sprk_regardingmatter_value"] = m.Id.ToString("D"),
                        }));
                    return (IReadOnlyList<Dictionary<string, System.Text.Json.JsonElement>>)rows
                        .Select(r => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(
                            System.Text.Json.JsonSerializer.Serialize(r))!)
                        .ToList();
                });
            services.RemoveAll<Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery>();
            services.AddSingleton(callerQueryMock.Object);
        });
    }

    /// <summary>
    /// Creates an HttpClient pre-configured with the test bearer token.
    /// The FakeAuthHandler recognises any non-empty Authorization header and
    /// injects the test user identity.
    /// </summary>
    public HttpClient CreateAuthenticatedClient()
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", WorkspaceTestConstants.TestBearerToken);

        return client;
    }

    /// <summary>
    /// Creates an HttpClient with NO authorization header for testing 401 scenarios.
    /// </summary>
    public HttpClient CreateUnauthenticatedClient()
    {
        return CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
    }
}

/// <summary>
/// The oid a shared workspace host's <see cref="FakeAuthHandler"/> issues: one value for the whole of a test, a new one for the
/// next (<see cref="WorkspaceTestFixture"/>.EnableSharedHost). The same shape as <see cref="WorkspaceTestConstants.TestUserId"/>
/// (not GUID-shaped, so nothing starts parsing it as a Guid).
/// </summary>
internal sealed class FakeCallerOid
{
    private volatile string _current = WorkspaceTestConstants.TestUserId;

    public string Current => _current;

    public void NewCaller() => _current = $"test-user-{Guid.NewGuid():D}";
}

/// <summary>
/// Fake authentication handler used exclusively in integration tests.
/// When an Authorization header is present (any non-empty value), it creates
/// a ClaimsPrincipal with the "oid" claim set to <see cref="WorkspaceTestConstants.TestUserId"/>.
/// When no Authorization header is present, authentication fails so the pipeline
/// returns 401 — this allows testing unauthorized scenarios.
/// </summary>
internal sealed class FakeAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "FakeAuth";

    public FakeAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // If no Authorization header → fail authentication so we get 401
        if (!Request.Headers.ContainsKey("Authorization"))
            return Task.FromResult(AuthenticateResult.Fail("No Authorization header"));

        var authHeader = Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(authHeader))
            return Task.FromResult(AuthenticateResult.Fail("Empty Authorization header"));

        // Build a test ClaimsPrincipal that:
        //   - WorkspaceAuthorizationFilter will accept (reads "oid" claim)
        //   - SpeAdminAuthorizationFilter will accept (checks "roles" claim for Admin/SystemAdmin)
        // A shared host registers FakeCallerOid (a new oid per test); every other host has none and keeps the fixed TestUserId.
        var oid = Context.RequestServices.GetService<FakeCallerOid>()?.Current ?? WorkspaceTestConstants.TestUserId;
        var claims = new[]
        {
            new Claim("oid", oid),
            new Claim(ClaimTypes.NameIdentifier, oid),
            new Claim(ClaimTypes.Name, "Test User"),
            new Claim("name", "Test User"),
            // Every real Entra access token carries `tid`; omitting it here made the fixture
            // unrepresentative and forced tests onto the X-Tenant-Id fallback (task 059).
            new Claim("tid", WorkspaceTestConstants.TestTenantId),
            // Admin role required by SpeAdminAuthorizationFilter
            new Claim("roles", "SystemAdmin"),
        };

        var identity = new ClaimsIdentity(claims, SchemeName);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, SchemeName);

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
