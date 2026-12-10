using Azure.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Tests.Integration.Workspace;
using Sprk.Bff.Api.Tests.Mocks;

namespace Sprk.Bff.Api.Tests;

public class CustomWebAppFactory : WebApplicationFactory<Program>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Add ALL configuration BEFORE the host is built
        // This ensures config is available during Program.cs service registration
        builder.ConfigureHostConfiguration(config =>
        {
            var dict = new Dictionary<string, string?>
            {
                // ServiceBus connection string for early validation
                ["ConnectionStrings:ServiceBus"] = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=test;SharedAccessKey=test",

                // CORS
                ["Cors:AllowedOrigins:0"] = "https://localhost:5173",

                // Azure AD / UAMI
                ["UAMI_CLIENT_ID"] = "test-client-id",
                ["TENANT_ID"] = "test-tenant-id",
                ["API_APP_ID"] = "test-app-id",
                ["API_CLIENT_SECRET"] = "test-secret",

                // AzureAd section for Microsoft Identity Web API authentication
                ["AzureAd:Instance"] = "https://login.microsoftonline.com/",
                ["AzureAd:TenantId"] = "test-tenant-id",
                ["AzureAd:ClientId"] = "test-app-id",
                ["AzureAd:Audience"] = "api://test-app-id",

                // Graph options (required by GraphOptions validation)
                ["Graph:TenantId"] = "test-tenant-id",
                ["Graph:ClientId"] = "test-client-id",
                ["Graph:ClientSecret"] = "test-client-secret",
                ["Graph:ManagedIdentity:Enabled"] = "false",
                ["Graph:Scopes:0"] = "https://graph.microsoft.com/.default",

                // PublicConfig options (customer-provisioning-orchestration-r1 task 087)
                // Tier-1 fail-fast at startup — required for GET /api/config endpoint and for
                // any test that boots the host (the ValidateOnStart() gate fires unconditionally).
                ["PublicConfig:BffUrl"] = "https://spaarke-bff-test.example.com",
                ["PublicConfig:MsalClientId"] = "test-app-id",
                ["PublicConfig:TenantId"] = "test-tenant-id",
                ["PublicConfig:FeatureFlags:testFeatureEnabled"] = "true",
                ["PublicConfig:FeatureFlags:testFeatureDisabled"] = "false",

                // Dataverse options (required by DataverseOptions validation)
                ["Dataverse:EnvironmentUrl"] = "https://test.crm.dynamics.com",
                ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
                ["Dataverse:ClientId"] = "test-client-id",
                ["Dataverse:ClientSecret"] = "test-client-secret",
                ["Dataverse:TenantId"] = "test-tenant-id",

                // ServiceBus options (required by ServiceBusOptions validation)
                ["ServiceBus:ConnectionString"] = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=test;SharedAccessKey=test",
                ["ServiceBus:QueueName"] = "sdap-jobs",

                // DocumentIntelligence options (required for endpoint registration)
                ["DocumentIntelligence:Enabled"] = "true",
                ["DocumentIntelligence:OpenAiEndpoint"] = "https://test.openai.azure.com/",
                ["DocumentIntelligence:OpenAiKey"] = "test-key",
                ["DocumentIntelligence:OpenAiDeployment"] = "gpt-4o",
                ["Analysis:Enabled"] = "true",

                // RB-T070-03 Path 1 (owner-approved 2026-06-01): activate the test seam in
                // AnalysisChatContextResolver. When ON, non-GUID analysisIds return a canned
                // response (echoes the original stub-resolver behavior the 7 affected tests
                // were written against). Production never sets this key, so the seam is
                // dormant in real traffic. See ADR-010 / ADR-018 / decision D-12.
                ["Analysis:UseStubResolver"] = "true",

                // AI Search options (required for IRagService)
                ["DocumentIntelligence:AiSearchEndpoint"] = "https://test.search.windows.net",
                ["DocumentIntelligence:AiSearchKey"] = "test-search-key",

                // Office rate limiting (disabled for tests)
                ["OfficeRateLimit:Enabled"] = "false",

                // Redis options (disabled for tests)
                ["Redis:Enabled"] = "false",
                // spaarke-redis-cache-remediation-r1 task 003 (FR-02 fail-fast): CacheModule now
                // throws unless either Redis is enabled OR AllowInMemoryFallback is set AND env
                // is Development. Opt the test host into the in-memory fallback branch so the
                // host can build. See bff-extensions.md §F.2 (Fixture-Config-FIRST).
                ["Redis:AllowInMemoryFallback"] = "true",

                // ModelSelector options
                ["ModelSelector:DefaultModel"] = "gpt-4o",

                // AzureOpenAI options (required by AiModule for IChatClient registration)
                ["AzureOpenAI:Endpoint"] = "https://test.openai.azure.com/",
                ["AzureOpenAI:ChatModelName"] = "gpt-4o",

                // Record Matching (gates the record-matching services and admin endpoints; the attachment-classification
                // job that also needed it was deleted by spaarke-ai-platform-consolidation-r1 task 032)
                ["DocumentIntelligence:RecordMatchingEnabled"] = "true",

                // AiSearchResilience options (ValidateDataAnnotations)
                ["AiSearchResilience:MaxRetryAttempts"] = "3",
                ["AiSearchResilience:CircuitBreakerFailureThreshold"] = "5",
                ["AiSearchResilience:CircuitBreakerDuration"] = "00:00:30",

                // GraphResilience options
                ["GraphResilience:MaxRetryAttempts"] = "3",
                ["GraphResilience:RetryDelay"] = "00:00:01",
                ["GraphResilience:CircuitBreakerFailureThreshold"] = "5",
                ["GraphResilience:CircuitBreakerDuration"] = "00:00:30",

                // SpeAdmin options (required by SpeAdminModule)
                ["SpeAdmin:KeyVaultUri"] = "https://test.vault.azure.net/",

                // ManagedIdentity options (required by DataverseWebApiClient in SpeAdminModule)
                ["ManagedIdentity:ClientId"] = "test-managed-identity-client-id",

                // CosmosPersistence options (required by AiPersistenceModule — raw config read, not bound to Options class)
                // Missing this key causes InvalidOperationException at Program.cs line 107 during host build
                // Affects: ALL failing tests using CustomWebAppFactory (fires before any test assertion runs)
                // Source: projects/sdap-bff.api-test-suite-repair/notes/spikes/factory-config-gaps.md (task 017 inventory)
                ["CosmosPersistence:Endpoint"] = "https://test.documents.azure.com:443/",
                ["CosmosPersistence:DatabaseName"] = "spaarke-ai-test",

                // AgentService options (required by AgentServiceOptions ValidateDataAnnotations + ValidateOnStart)
                // Missing these causes OptionsValidationException at Program.cs line 107 during host build
                // ADR-018: Enabled=false keeps the kill-switch OFF in tests (no accidental Foundry network calls)
                // Source: projects/sdap-bff.api-test-suite-repair/notes/spikes/factory-config-gaps.md (task 017 inventory)
                ["AgentService:Enabled"] = "false",
                ["AgentService:Endpoint"] = "https://test.services.ai.azure.com/api/projects/test-project",
                ["AgentService:AgentId"] = "test-agent-id",
                ["AgentService:MaxConcurrency"] = "4",
                ["AgentService:ThreadCacheExpiryMinutes"] = "60"
            };
            config.AddInMemoryCollection(dict!);
        });

        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // spaarke-redis-cache-remediation-r1 task 003 (FR-02): CacheModule's in-memory fallback
        // branch requires IHostEnvironment.IsDevelopment(). "Testing" environment trips Branch (c)
        // and throws at startup. Switch to "Development" so the fallback path runs, then
        // explicitly disable ValidateScopes (previously implicit under "Testing") to preserve
        // the pre-existing behavior — the production codebase has known singleton→scoped DI
        // lifetime issues unrelated to this PR.
        builder.UseEnvironment("Development");
        builder.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = false;
            options.ValidateOnBuild = false;
        });

        // Use ConfigureTestServices to replace services AFTER the app's services are registered.
        // This ensures our fakes override the real implementations registered in Program.cs.
        builder.ConfigureTestServices(services =>
        {
            // Task 188 r3 slice B: the internal document routes' narrowing is not under test here (see DocumentRouteExternalNarrowingTests).
            Sprk.Bff.Api.Tests.TestInfrastructure.AllVisibleDocumentNarrowing.UseAllVisibleDocumentNarrowing(services);

            // spaarke-redis-cache-remediation-r1 task 003 follow-up: under "Development" the
            // minimal-API binder defaults to ThrowOnBadRequest=true (vs false in other envs);
            // missing-required-query-param then surfaces as BadHttpRequestException → our
            // global exception handler maps it to 500 instead of the framework's built-in 400.
            // Restore the production-equivalent contract for tests by forcing ThrowOnBadRequest=false.
            services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(options =>
            {
                options.ThrowOnBadRequest = false;
            });

            // ---------------------------------------------------------------
            // AUTHENTICATION: Replace JWT/OIDC with a fake handler that
            // injects a known test identity when an Authorization header is
            // present. This satisfies RequireAuthorization() on endpoints.
            // ---------------------------------------------------------------
            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = FakeAuthHandler.SchemeName;
                options.DefaultChallengeScheme = FakeAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, FakeAuthHandler>(
                FakeAuthHandler.SchemeName, _ => { });

            // Override Microsoft Identity Web's PostConfigure which replaces our
            // DefaultAuthenticateScheme/DefaultChallengeScheme. This forces the
            // fake authentication handler to be used throughout the request pipeline.
            services.PostConfigure<Microsoft.AspNetCore.Authentication.AuthenticationOptions>(options =>
            {
                options.DefaultAuthenticateScheme = FakeAuthHandler.SchemeName;
                options.DefaultChallengeScheme = FakeAuthHandler.SchemeName;
            });

            // ---------------------------------------------------------------
            // GRAPH CLIENT FACTORY: Replace with a fake that does NOT perform
            // real MSAL OBO token exchange against Azure AD. Without this,
            // any endpoint that calls SpeFileStore (OBO, upload, file ops)
            // would attempt a real token exchange with the test "Bearer test-token",
            // which Azure AD rejects. The global exception handler maps
            // MsalServiceException → 401, causing spurious auth failures.
            // ---------------------------------------------------------------
            services.RemoveAll<IGraphClientFactory>();
            services.AddSingleton<IGraphClientFactory, FakeGraphClientFactory>();

            // ---------------------------------------------------------------
            // HOSTED SERVICES: Remove background workers that depend on
            // services not fully configured in the test environment.
            // ---------------------------------------------------------------
            services.RemoveAll<IHostedService>();

            // Mock IDataverseService to avoid real Dataverse connection in tests
            var dataverseServiceMock = new Mock<IDataverseService>();
            dataverseServiceMock.Setup(d => d.TestConnectionAsync()).ReturnsAsync(true);
            services.RemoveAll<IDataverseService>();
            services.AddSingleton(dataverseServiceMock.Object);

            // ---------------------------------------------------------------
            // TOKEN CREDENTIAL: the test host must never authenticate for real.
            //
            // Program.cs registers TokenCredential as ManagedIdentityCredentialFactory.Create(...),
            // which returns a DefaultAzureCredential. Nothing here replaced it, so every test host
            // ran the real probe chain — environment, workload identity, IMDS (169.254.169.254),
            // Azure CLI. The IMDS leg is the one that hurts: on a machine that is not in Azure it
            // does not fail fast, and the FIRST caller to reach it blocked until HttpClient's
            // 100-second default timeout aborted the whole request.
            //
            // That is the entire mechanism behind a failure that had been read as five separate
            // problems. DefaultAzureCredential caches which source answered, so only the first
            // caller pays; every later call returns fast. Whichever test happened to hit an
            // outbound-authenticating path FIRST timed out and the rest passed — so the failing
            // set rotated between runs, every failure lasted ~100s regardless of subject, and a
            // test that passed in the full suite failed on its own. GetPersonas_AcceptsSort-
            // Parameters passes in the suite and fails at 1m41 in isolation; that asymmetry is the
            // proof, and it is not something an assertion could have been wrong about.
            //
            // Fixed at the FIXTURE per bff-extensions.md §F.2 (Fixture-Config-FIRST): a real
            // credential in a test host is a non-contract fixture value, so the fixture is the
            // defect. No assertion is relaxed and no production code changes — the credential is
            // simply not a real one any more.
            //
            // Keep this registration LAST so it wins over anything registered above. The stub and the
            // full diagnosis live in TestTokenCredential — this is not the only fixture that needs it.
            services.UseStubTokenCredential();
        });
    }
}
