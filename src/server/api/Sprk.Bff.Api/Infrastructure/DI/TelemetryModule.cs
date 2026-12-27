using OpenTelemetry.Trace;
using Sprk.Bff.Api.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI registration module for OpenTelemetry, health checks, and circuit breaker services (ADR-010).
/// </summary>
public static class TelemetryModule
{
    /// <summary>
    /// Log-level defaults for SDK categories whose Information lines only duplicate dependency telemetry (#3801).
    /// Measured on dev 2026-12-06: AppTraces about 2.5 M rows/day (about 56 GB/month); <c>Azure.Identity</c> alone
    /// about 1.7 M/day (one line per GetToken, forwarded from the Azure SDK EventSource), then the
    /// <c>System.Net.Http.HttpClient.*</c> "Start processing / Received response" pairs and
    /// <c>Microsoft.IdentityModel</c>. The BFF ships no appsettings.json, so without these every environment logged
    /// these categories at Information. Applied as the lowest-precedence configuration source, so app settings and
    /// environment variables (e.g. <c>Logging__LogLevel__Azure.Identity=Information</c>) still win.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string?> LogLevelDefaults = new Dictionary<string, string?>
    {
        ["Logging:LogLevel:Azure.Identity"] = "Warning",
        ["Logging:LogLevel:Azure.Core"] = "Warning",
        ["Logging:LogLevel:System.Net.Http.HttpClient"] = "Warning",
        ["Logging:LogLevel:Microsoft.IdentityModel"] = "Warning",
    };

    /// <summary>
    /// Inserts <see cref="LogLevelDefaults"/> as the first (lowest-precedence) configuration source. Deliberately
    /// not <c>builder.Logging.AddFilter</c>: a code filter would beat app settings and stop an operator turning a
    /// category back on.
    /// </summary>
    public static T AddTelemetryLogLevelDefaults<T>(this T configuration) where T : IConfigurationBuilder
    {
        configuration.Sources.Insert(0, new Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource
        {
            InitialData = LogLevelDefaults,
        });
        return configuration;
    }

    /// <summary>
    /// Adds OpenTelemetry metrics/tracing, health checks (Redis), and circuit breaker registry.
    /// </summary>
    public static IServiceCollection AddTelemetryModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // OpenTelemetry
        services.AddOpenTelemetry()
            .WithMetrics(metrics =>
            {
                metrics.AddMeter("Sprk.Bff.Api.Ai");
                metrics.AddMeter("Sprk.Bff.Api.Rag");
                metrics.AddMeter("Sprk.Bff.Api.Cache");
                metrics.AddMeter("Sprk.Bff.Api.CircuitBreaker");
                metrics.AddMeter("Sprk.Bff.Api.Finance");
                metrics.AddMeter(Sprk.Bff.Api.Services.Intake.IntakeEmailMetrics.MeterName); // task 040: the email door's sender cap
                metrics.AddMeter(Sprk.Bff.Api.Api.Events.EventEndpoints.MeterName); // task 097: event audit-log write failures
                // AI Safety meter (AIPU2-020): Prompt Shield blocked_total + latency_ms
                metrics.AddMeter(Sprk.Bff.Api.Telemetry.PromptShieldTelemetry.MeterName);
                // AI Capabilities meter (AIPU2-011): ai_capability_manifest_refresh_total
                metrics.AddMeter("Sprk.Bff.Api.AiCapabilities");
                // AI Latency meter (AIPU2-066): TTFT, TBT, TTLT, prompt tokens, routing latency
                metrics.AddMeter(Sprk.Bff.Api.Telemetry.AiLatencyTelemetry.MeterName);
                // Insights Engine Widgets r1 meter (project ai-spaarke-insights-engine-widgets-r1 task 050):
                // widget.insightcard.invoked + widget.insightcard.duration with bounded dimensions per NFR-06.
                metrics.AddMeter(Sprk.Bff.Api.Telemetry.InsightWidgetsTelemetry.MeterName);
                // Event Rules meter (FR-P1-03 / NFR-09 "enforced AND telemetered") — registration
                // added by spaarke-ai-architecture-redesign-r1 task 054 (FR-P4-05): the meter existed
                // since task 022 but was never AddMeter'd, so eventpath.execution /
                // eventpath.bound_denial were silently dropped from the App Insights export.
                metrics.AddMeter(Sprk.Bff.Api.Services.Ai.EventRules.EventRulesTelemetry.MeterName);
                // Cosmos persistence write-failure counter (spaarkeai-compose-r7 R-5, 2026-08-18):
                // cosmos.write_failures{container} makes a SILENT total write outage (swallowed at
                // Warning per ADR-015 D-06) alertable. Without this, the ttl:null → 400 regression
                // froze History + memory for 11 days with no failing request and no read signal.
                metrics.AddMeter(Sprk.Bff.Api.Telemetry.CosmosPersistenceTelemetry.MeterName);
                // Compose save-outcome counter (spaarkeai-compose-r8 task 013, FR-S10): one increment
                // per terminal save state, tagged outcome + bounded cause. R5/R6/R7 each shipped with
                // the save button dead for some document class and the discovery mechanism was owner
                // UAT — there was no metric that could have gone red. MUST stay registered: an
                // unregistered meter is silently dropped from the App Insights export (the trap the AI
                // redesign's task 054 found for the Event Rules meter, which existed unregistered).
                metrics.AddMeter(Sprk.Bff.Api.Telemetry.ComposeSaveTelemetry.MeterName);
                // Signal-writer failure counter (spaarke-ontology-platform-r1 task 030 rework, owner
                // directive 2026-10-04): ontology.writer.failures{reason}. The writer fails closed by
                // design, so a broken credential or a refused write must be observable, not silently
                // indistinguishable from "no conditions found". MUST stay registered — an unregistered
                // meter is silently dropped from the App Insights export (the same trap the two comments
                // above this one each record for a different meter).
                metrics.AddMeter(Sprk.Bff.Api.Telemetry.OntologyWriterTelemetry.MeterName);
                // Step timings (bff-performance-r1 task 004, FR-08): bff.step.duration{route,step,outcome} for the record-create steps,
                // the email send's stages and the post-send job's stages. The communication meter was never registered, so its
                // instruments (this one and the older communication.* counters) were dropped from the App Insights export.
                // MUST stay registered: an unregistered meter is silently dropped (the trap the registrations above record).
                metrics.AddMeter(Sprk.Bff.Api.Telemetry.CommunicationTelemetry.MeterName);
                // #4177: notification.owner_refused{producer,reason}, a notice not written because its recipient cannot own the outbox
                // row. The producers swallow failures by design (NFR-05), so without it a lost notice is not observable. MUST stay
                // registered: an unregistered meter is silently dropped (the trap the registrations above record).
                metrics.AddMeter(Sprk.Bff.Api.Telemetry.NotificationOwnerTelemetry.MeterName);
            })
            .WithTracing(tracing =>
            {
                tracing.AddSource("Sprk.Bff.Api.Ai");
                tracing.AddSource("Sprk.Bff.Api.Rag");
                tracing.AddSource("Sprk.Bff.Api.Finance");
                // Insights Engine Widgets r1 ActivitySource (task 050): distributed-trace spans for
                // InsightSummaryCard invocations through /api/insights/ask.
                tracing.AddSource(Sprk.Bff.Api.Telemetry.InsightWidgetsTelemetry.MeterName);
                // spaarke-redis-cache-remediation-r1 task 040 closure: capture
                // StackExchange.Redis dependency calls so App Insights "Dependencies"
                // surfaces Redis traffic. Without this, the default App Insights SDK
                // does NOT auto-instrument StackExchange.Redis. The Redis instrumentation
                // resolves `IConnectionMultiplexer` from DI at startup; in dev-fallback
                // mode it picks up `NullConnectionMultiplexer` (per ADR-032 symmetric
                // registration) and emits no spans, which is the intended no-op.
                tracing.AddRedisInstrumentation();
            });

        // Request-first trace sampling (#2158, #3801). The distro's default sampler keeps 5 root traces/s in total;
        // the scheduled jobs' parentless Dataverse and GetToken spans (about 19 root traces/s on dev) spent it, so
        // user requests were kept about 1 time in 7–10 and lost their dependencies and logs with them.
        // ORDER IS LOAD-BEARING: callbacks run in registration order and the last SetSampler wins. This module is
        // registered after UseAzureMonitor() in Program.cs, so this sampler replaces the distro's — including one the
        // distro built from OTEL_TRACES_SAMPLER / OTEL_TRACES_SAMPLER_ARG, which have no effect while
        // Mode=RequestFirst. Proven against the real host by Issue2158_RequestFirstSamplerTests.
        // Mode=Distro sets nothing and leaves the distro's sampler (and those app settings) in charge.
        // Trace-based log sampling is untouched: logs inside a kept request are kept; logs with no trace context
        // (scheduled-job lines, ScheduledJobHost starts no Activity, #3125) are never sampled.
        services
            .AddOptions<TraceSamplingOptions>()
            .Bind(configuration.GetSection(TraceSamplingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.ConfigureOpenTelemetryTracerProvider((sp, tracing) =>
        {
            var sampling = sp.GetRequiredService<IOptions<TraceSamplingOptions>>().Value;
            if (sampling.Mode == TraceSamplingMode.RequestFirst)
            {
                tracing.SetSampler(new Sprk.Bff.Api.Telemetry.RequestFirstSampler(
                    sampling.RequestRatio, sampling.BackgroundRatio));
                // Roots from our own Sprk.* / Spaarke.* sources are units of work (detached playbook runs, job
                // handlers) kept at RequestRatio; the sampler cannot see the source name, this processor can.
                tracing.AddProcessor(new Sprk.Bff.Api.Telemetry.RequestFirstOwnSourceProcessor(
                    sampling.RequestRatio, sampling.BackgroundRatio));
            }
        });

        // ILogger scopes → Azure Monitor (#3240). OpenTelemetry leaves IncludeScopes off by default, and the
        // Azure Monitor distro (UseAzureMonitor in Program.cs) does not turn it on, so no BeginScope value
        // reached App Insights: AuditEnrichmentMiddleware's SIEM fields (oid / appid / obo / tenantId /
        // correlationId) and every job scope (JobId, RunId, CorrelationId) were dropped from every log
        // record. Every BeginScope site in this app carries identifiers only (checked 2026-12-01; keep it
        // that way, ADR-015). Framework scopes also export: hosting's RequestId / RequestPath and
        // IHttpClientFactory's "HTTP {HttpMethod} {Uri}" (query string redacted). Those paths are already
        // exported by request and dependency telemetry and the factory's own Information records, so this
        // adds no new kind of data; a Graph path can name a mailbox address (e.g. /users/{address}/...).
        services.Configure<OpenTelemetry.Logs.OpenTelemetryLoggerOptions>(options => options.IncludeScopes = true);

        // Circuit Breaker Registry
        services.AddSingleton<Sprk.Bff.Api.Infrastructure.Resilience.ICircuitBreakerRegistry,
            Sprk.Bff.Api.Infrastructure.Resilience.CircuitBreakerRegistry>();

        // AI Search Resilience Options
        services
            .AddOptions<AiSearchResilienceOptions>()
            .Bind(configuration.GetSection(AiSearchResilienceOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Resilient Search Client
        services.AddSingleton<Sprk.Bff.Api.Infrastructure.Resilience.IResilientSearchClient,
            Sprk.Bff.Api.Infrastructure.Resilience.ResilientSearchClient>();
        // D9-01 (config-deployment): removed Console.WriteLine startup echo that bypassed the
        // ILogger/OTel pipeline. This runs at service-registration time (pre-host-build) where no
        // ILogger is available; the registration itself is the source of truth, so the echo was noise.

        // Health check - Redis availability (/healthz). An async PING on the app's own singleton multiplexer,
        // resolved by the health-check factory; see RedisHealthCheck for why this replaced the inline lambda
        // that built a new service provider on every probe.
        var redisEnabled = configuration.GetValue<bool>("Redis:Enabled");
        services.AddHealthChecks()
            .Add(new HealthCheckRegistration(
                "redis",
                sp => new Sprk.Bff.Api.Infrastructure.Cache.RedisHealthCheck(
                    redisEnabled ? sp.GetRequiredService<StackExchange.Redis.IConnectionMultiplexer>() : null),
                failureStatus: null,
                tags: null));

        return services;
    }
}
