using Sprk.Bff.Api.Infrastructure.Sse;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Services.Ai.Safety.Citations;
using Sprk.Bff.Api.Services.Ai.Safety.CrossMatter;
using Sprk.Bff.Api.Services.Ai.Security;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI registration module for AI Safety services (ADR-010: feature module pattern).
/// </summary>
/// <remarks>
/// Registers the safety perimeter services introduced in Spaarke AI Platform Unification R2.
///
/// UNCONDITIONAL registrations:
///   1. PromptShieldService          — Prompt injection / jailbreak detection (scoped)   [AIPU2-020]
///   2. PromptShieldTelemetry        — OTEL metrics for Prompt Shield (singleton)         [AIPU2-020]
///   3. Named HttpClient "ContentSafety" — pre-configured for Content Safety REST API    [AIPU2-020]
///   4. IGroundednessCheckService    — Post-LLM groundedness annotation (scoped)         [AIPU2-021]
///
/// Planned (registered by future AIPU2 tasks):
///   5. ContentSafetyService   — Azure AI Content Safety integration (prompt + completion screening)
///
/// Prerequisites (must already be registered before calling AddAiSafetyModule):
///   - <c>IConfiguration</c>  — registered by the host
///   - <c>ILogger&lt;T&gt;</c> — registered via <c>AddLogging</c> (implicit in WebApplication.CreateBuilder)
///
/// Content Safety endpoint (task 246, plan G26): <c>AiSafety:ContentSafety:Endpoint</c> is REQUIRED outside
/// Development and Testing — startup throws without it. There is no default: the old fallback named Spaarke's
/// dev account, so a stamp missing the setting would have sent customer prompt text to it (and failed open).
/// Customer stamps get their own account's endpoint from customer.bicep + H4b. In Development/Testing an unset
/// endpoint registers the client with no base address; every scan then fails open through the services'
/// existing catch (logged warning, <c>ai.safety.shield_evaluations outcome=failed_open_error</c>).
///
/// Usage in Program.cs:
/// <code>
/// builder.Services.AddAiSafetyModule(builder.Configuration, builder.Environment);
/// </code>
/// </remarks>
public static class AiSafetyModule
{
    /// <summary>Configuration key for the Content Safety endpoint (app setting <c>AiSafety__ContentSafety__Endpoint</c>).</summary>
    public const string EndpointConfigKey = "AiSafety:ContentSafety:Endpoint";

    /// <summary>How long the named client keeps an idle connection to Content Safety open for the next check.</summary>
    internal static readonly TimeSpan ContentSafetyIdleConnectionTimeout = TimeSpan.FromSeconds(100);

    /// <summary>The longest that the named client uses one connection to Content Safety.</summary>
    internal static readonly TimeSpan ContentSafetyConnectionLifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Registers AI Safety services with the DI container.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="environment">Host environment — the Content Safety endpoint is required outside Development/Testing.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// <see cref="EndpointConfigKey"/> is unset outside Development/Testing, or is not an absolute https URI.
    /// </exception>
    public static IServiceCollection AddAiSafetyModule(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // Named HttpClient "ContentSafety" — base address from AiSafety:ContentSafety:Endpoint (task 246: no
        // default; required outside Development/Testing — see the remarks above).
        var contentSafetyBaseAddress = ResolveContentSafetyBaseAddress(configuration, environment);

        // ContentSafetyTokenProvider — singleton: caches the Entra ID bearer token for both
        // clients below and across their handlers (a token fetch per scan would take from the
        // scan's time limit). Wraps ManagedIdentityCredentialFactory (ADR-028 cascade).
        // Factory registration pins the IConfiguration ctor (the TokenCredential overload is a test seam).
        services.AddSingleton(sp =>
            new ContentSafetyTokenProvider(sp.GetRequiredService<IConfiguration>()));

        // ContentSafetyAuthHandler — transient (HttpClientFactory manages handler lifetime: that of the
        // process for the named client below).
        // Attaches managed-identity bearer auth when AiSafety:ContentSafety:ManagedIdentity:Enabled
        // is true OR no API key is configured; otherwise attaches Ocp-Apim-Subscription-Key.
        // Config is read at call time (supports Key Vault rotation). Assessment rec 3 / ADR-028.
        // Applies to BOTH consumers of this named client (PromptShieldService + GroundednessCheckService).
        services.AddTransient<ContentSafetyAuthHandler>();

        // The timeout is the groundedness check's limit. PromptShieldService sets its own limit per scan and turns this
        // timeout off on its own client instances.
        services.AddHttpClient(PromptShieldService.HttpClientName, client =>
        {
            client.BaseAddress = contentSafetyBaseAddress;
            client.DefaultRequestHeaders.Add("Accept", "application/json");
            client.Timeout = GroundednessCheckService.CallTimeout;
        })
        // One handler for the life of the process, so that its idle connections are kept; the connections themselves are
        // renewed, so that a change of the service's address is followed. Cookies would otherwise stay as long as the handler.
        // A connection is not used again once its close has arrived: SocketsHttpHandler opens a new one. A connect has the
        // limit of a single check, so that one without an answer does not hold up the checks after it.
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = ContentSafetyIdleConnectionTimeout,
            PooledConnectionLifetime = ContentSafetyConnectionLifetime,
            ConnectTimeout = PromptShieldService.SingleCheckLimit(configuration),
            UseCookies = false,
        })
        .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
        .AddHttpMessageHandler<ContentSafetyAuthHandler>();

        // Task 230b — the keyless proof's Content Safety client: same base address, same ContentSafetyAuthHandler, but a
        // timeout long enough for the identity's answer to arrive (the client above is held to the groundedness check's limit,
        // so a probe through it would report a timeout, not a refusal). Used only by AiKeylessProbe.
        services.AddHttpClient(Sprk.Bff.Api.Services.Ai.Diagnostics.AiKeylessProbe.ContentSafetyProbeHttpClientName, client =>
        {
            client.BaseAddress = contentSafetyBaseAddress;
            client.DefaultRequestHeaders.Add("Accept", "application/json");
            client.Timeout = Sprk.Bff.Api.Infrastructure.Diagnostics.KeylessProbeRunner.DefaultTimeout;
        })
        .AddHttpMessageHandler<ContentSafetyAuthHandler>();

        // PromptShieldTelemetry — singleton: Meter instances are thread-safe and long-lived.
        // ADR-010: no interface needed (single implementation, no seam required for testing).
        services.AddSingleton<PromptShieldTelemetry>();

        // IPromptShieldService / PromptShieldService — scoped: one instance per HTTP request.
        // Scoped lifetime ensures that per-request cancellation tokens and logging context
        // are correctly propagated from the outer request pipeline.
        services.AddScoped<IPromptShieldService, PromptShieldService>();

        // GroundednessCheckTelemetry — singleton: OTEL Meter instances are thread-safe.
        // ADR-010: no interface needed (single implementation, no seam required for testing).
        services.AddSingleton<GroundednessCheckTelemetry>();

        // IGroundednessCheckService / GroundednessCheckService — AIPU2-021
        // Scoped: one instance per HTTP request. Resolves named HttpClient "ContentSafety" via
        // IHttpClientFactory. Interface registered for testability (ADR-010: seam required —
        // unit tests inject a stub without hitting the real Content Safety API).
        services.AddScoped<IGroundednessCheckService>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = factory.CreateClient(PromptShieldService.HttpClientName);
            var logger = sp.GetRequiredService<ILogger<GroundednessCheckService>>();
            var telemetry = sp.GetRequiredService<GroundednessCheckTelemetry>();
            return new GroundednessCheckService(httpClient, logger, telemetry);
        });

        // ICitationVerificationService / CitationVerificationService — AIPU2-022
        // Singleton: stateless orchestrator; all IVerificationProvider implementations are also singletons.
        // ADR-010: interface registered for testability (unit tests inject stub providers).
        services.AddSingleton<ICitationVerificationService, CitationVerificationService>();

        // InternalIndexProvider — AIPU2-023
        // Singleton: stateless; SearchClient is thread-safe and long-lived.
        // Handles CaseLaw, Statute, and Regulation types against spaarke-rag-references index.
        // Registered as IVerificationProvider so CitationVerificationService receives it via
        // IEnumerable<IVerificationProvider> constructor injection.
        services.AddSingleton<IVerificationProvider>(sp =>
            new InternalIndexProvider(
                sp.GetRequiredService<IConfiguration>(),
                sp.GetRequiredService<Azure.Core.TokenCredential>(),
                sp.GetRequiredService<ILogger<InternalIndexProvider>>()));


        // CitationSafetyCheck — AIPU2-065
        // Scoped: one instance per HTTP request. Depends on ICitationVerificationService (singleton).
        // Factory-pattern callers (e.g. SafetyPipelineMiddleware) resolve this from the DI scope
        // to avoid constructing the CitationVerificationService dependency chain manually.
        services.AddScoped<CitationSafetyCheck>();

        // ISseEventValidator / SseEventValidator -- AIPU2-026
        services.AddSingleton<ISseEventValidator, SseEventValidator>();

        // SseValidationTelemetry -- AIPU2-026
        services.AddSingleton<SseValidationTelemetry>();

        // SseOutputGuard -- AIPU2-026
        // Scoped: one instance per HTTP request. Validates SSE tool output payloads.
        services.AddScoped<SseOutputGuard>();

        // IPrivilegeGroupResolver — AIPU2-027
        // Singleton: the implementation uses IHttpContextAccessor (singleton accessor) to access
        // the per-request HttpContext at call time, avoiding a captive dependency issue with
        // IRagService (also singleton). IMemoryCache and IGraphClientFactory are singletons.
        // Interface registered for testability (unit tests inject a stub resolver).
        services.AddSingleton<IPrivilegeGroupResolver, PrivilegeGroupResolver>();

        // IMatterContextDetector — AIPU2-028 (FR-408: cross-matter conversation safety)
        // Scoped: one per HTTP request; stateless between turns but bound to request logging context.
        services.AddScoped<IMatterContextDetector, MatterContextDetector>();

        // IConversationHistorySanitizer — AIPU2-028
        // Scoped: one per HTTP request; stateless between turns.
        services.AddScoped<IConversationHistorySanitizer, ConversationHistorySanitizer>();

        // CrossMatterSafetyTelemetry — AIPU2-028
        // Singleton: Meter instances are thread-safe and long-lived.
        // ADR-010: no interface needed (single concrete implementation, no test seam required —
        // tests that need silence simply don't assert on OTEL counters).
        services.AddSingleton<CrossMatterSafetyTelemetry>();

        return services;
    }

    /// <summary>
    /// The Content Safety base address, or <c>null</c> in Development/Testing when the endpoint is unset (scans then
    /// fail open). Throws outside Development/Testing when it is unset, and anywhere when it is not an absolute https URI.
    /// </summary>
    internal static Uri? ResolveContentSafetyBaseAddress(IConfiguration configuration, IHostEnvironment environment)
    {
        var endpoint = configuration[EndpointConfigKey];
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            // Same carve-out as CacheModule: WebApplicationFactory hosts run as Testing; App Service never does.
            var isLocalLike = environment.IsDevelopment() ||
                string.Equals(environment.EnvironmentName, "Testing", StringComparison.OrdinalIgnoreCase);
            if (isLocalLike)
            {
                return null;
            }

            throw new InvalidOperationException(
                $"'{EndpointConfigKey}' is not set (app setting 'AiSafety__ContentSafety__Endpoint'). It is required for " +
                $"AiSafetyModule in every environment except Development and Testing (current ASPNETCORE_ENVIRONMENT='{environment.EnvironmentName}'). " +
                "Set it to this environment's Azure AI Content " +
                "Safety endpoint (https://{account}.cognitiveservices.azure.com/). There is no default: Prompt Shield and " +
                "groundedness checks must go to this environment's own account. Customer stamps get it from customer.bicep " +
                "and H4b (task 246).");
        }

        if (!Uri.TryCreate(endpoint.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"'{EndpointConfigKey}' must be an absolute https URI (https://{{account}}.cognitiveservices.azure.com/).");
        }

        return uri;
    }
}
