using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenTelemetry.Instrumentation.Http;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Connectors area of the docketing rules engine (spaarke-rules-engine-r1 task 502; FR-30, design 9.3): the office-feed pollers, ADR-036
// IScheduledJobs (never a hand-rolled timer, ADR-052). Registered here only (ADR-010). Task 503 (TSDR) adds its client and job beside ODP's and
// reuses ConnectorPoller, ConnectorCursorStore and WatchedRightReader. No Sprk.Connect code (owner decision for 502).
//
// FLAG (ADR-018). Rules:Connectors:Odp:Enabled, default false: a run reads nothing, fetches no key and sends nothing. The schedule is also
// registered DISABLED. The tenant kill switches (killSwitches.engine and killSwitches.usptoOdpPoller) must allow it too.
//
// Placement (CLAUDE.md section 10, design 16.3): the BFF; the candidate intake, the rules store, the Dataverse identity and the scheduler lease
// live here.
public static partial class RulesModule
{
    static partial void AddConnectors(IServiceCollection services)
    {
        services.AddOptions<OdpPollerOptions>()
            // The other settings are read only when the flag asks for the connector: a bad value in one that is off cannot stop the host.
            .Configure<IConfiguration>((options, configuration) =>
            {
                var section = configuration.GetSection(OdpPollerOptions.SectionName);
                if (section["Enabled"] is { } flag && !string.IsNullOrWhiteSpace(flag)
                    && !string.Equals(flag.Trim(), bool.FalseString, StringComparison.OrdinalIgnoreCase))
                {
                    section.Bind(options);
                }
            })
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OdpPollerOptions>, OdpPollerOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);

        // No redirects: the key header would follow one. No factory request logging: the request line carries the application number.
        services.AddHttpClient(OdpClient.HttpClientName, client =>
            {
                client.BaseAddress = new Uri(OdpClient.BaseAddress);
                client.Timeout = TimeSpan.FromSeconds(30);
                client.MaxResponseContentBufferSize = 10 * 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();

        // The request path carries the application number and the HTTP instrumentation records the URL, so calls to the office's host are
        // left out of traces. PostConfigure, keeping any filter already set: every other host is traced as before.
        var officeHost = new Uri(OdpClient.BaseAddress).Host;
        services.PostConfigure<HttpClientTraceInstrumentationOptions>(options =>
        {
            var earlier = options.FilterHttpRequestMessage;
            options.FilterHttpRequestMessage = request =>
                !string.Equals(request.RequestUri?.Host, officeHost, StringComparison.OrdinalIgnoreCase) && (earlier?.Invoke(request) ?? true);
        });

        // A singleton: it is the serial queue of the environment's key.
        services.AddSingleton<OdpClient>();
        services.AddScoped<ConnectorCursorStore>();
        services.AddScoped<ConnectorPoller>();
        services.AddScoped<WatchedRightReader>();
        services.AddScoped<OdpPollerService>();
        services.AddScheduledJob<OdpPollerJob>(OdpPollerJob.DefaultCronSchedule, enabled: false);
    }
}
