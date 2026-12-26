using Microsoft.Extensions.DependencyInjection.Extensions;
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
            .BindConfiguration(OdpPollerOptions.SectionName);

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

        // A singleton: it is the serial queue of the environment's key.
        services.AddSingleton<OdpClient>();
        services.AddScoped<ConnectorCursorStore>();
        services.AddScoped<ConnectorPoller>();
        services.AddScoped<WatchedRightReader>();
        services.AddScoped<OdpPollerService>();
        services.AddScheduledJob<OdpPollerJob>(OdpPollerJob.DefaultCronSchedule, enabled: false);
    }
}
