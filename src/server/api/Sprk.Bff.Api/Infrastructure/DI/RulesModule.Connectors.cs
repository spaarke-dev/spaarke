using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenTelemetry.Instrumentation.Http;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Connectors area of the docketing rules engine (spaarke-rules-engine-r1 tasks 502 and 503; FR-30, design 9.3): the office-feed pollers,
// ADR-036 IScheduledJobs (never a hand-rolled timer, ADR-052). Registered here only (ADR-010). Each office has its options, client and job; the
// rest is shared. No Sprk.Connect code (owner decision for 502).
//
// FLAGS (ADR-018). Rules:Connectors:Odp:Enabled and Rules:Connectors:Tsdr:Enabled, default false: a run reads nothing, fetches no key and sends
// nothing. The schedules are also registered DISABLED. The tenant kill switches (killSwitches.engine and killSwitches.usptoOdpPoller or
// killSwitches.usptoTsdrPoller) must allow it too.
//
// Placement (CLAUDE.md section 10, design 16.3): the BFF; the candidate intake, the rules store, the Dataverse identity and the scheduler lease
// live here.
public static partial class RulesModule
{
    static partial void AddConnectors(IServiceCollection services)
    {
        services.AddOptions<OdpPollerOptions>()
            .Configure<IConfiguration>((options, configuration) => BindWhenEnabled(configuration.GetSection(OdpPollerOptions.SectionName), options))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OdpPollerOptions>, OdpPollerOptionsValidator>();

        services.AddOptions<TsdrPollerOptions>()
            .Configure<IConfiguration>((options, configuration) => BindWhenEnabled(configuration.GetSection(TsdrPollerOptions.SectionName), options))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TsdrPollerOptions>, TsdrPollerOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);

        AddOfficeTransport(services, OdpClient.HttpClientName, OdpClient.BaseAddress);
        AddOfficeTransport(services, TsdrClient.HttpClientName, TsdrClient.BaseAddress);

        // Singletons: each is the serial queue of the environment's key for its office.
        services.AddSingleton<OdpClient>();
        services.AddSingleton<TsdrClient>();
        services.AddScoped<ConnectorCursorStore>();
        services.AddScoped<ConnectorPoller>();
        services.AddScoped<WatchedRightReader>();
        services.AddScoped<ConnectorPollService>();
        services.AddScheduledJob<OdpPollerJob>(OdpPollerJob.DefaultCronSchedule, enabled: false);
        services.AddScheduledJob<TsdrPollerJob>(TsdrPollerJob.DefaultCronSchedule, enabled: false);
    }

    /// <summary>The other settings are read only when the flag asks for the connector: a bad value in one that is off cannot stop the host.</summary>
    private static void BindWhenEnabled(IConfigurationSection section, ConnectorOptions options)
    {
        if (section["Enabled"] is { } flag && !string.IsNullOrWhiteSpace(flag)
            && !string.Equals(flag.Trim(), bool.FalseString, StringComparison.OrdinalIgnoreCase))
        {
            section.Bind(options);
        }
    }

    private static void AddOfficeTransport(IServiceCollection services, string httpClientName, string baseAddress)
    {
        // No redirects: the key header would follow one. No factory request logging: the request line carries the office number.
        services.AddHttpClient(httpClientName, client =>
            {
                client.BaseAddress = new Uri(baseAddress);
                client.Timeout = TimeSpan.FromSeconds(30);
                client.MaxResponseContentBufferSize = 10 * 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();

        // The request path carries the office number and the HTTP instrumentation records the URL, so calls to the office's host are left out
        // of traces. PostConfigure, keeping any filter already set: every other host is traced as before.
        var officeHost = new Uri(baseAddress).Host;
        services.PostConfigure<HttpClientTraceInstrumentationOptions>(options =>
        {
            var earlier = options.FilterHttpRequestMessage;
            options.FilterHttpRequestMessage = request =>
                !string.Equals(request.RequestUri?.Host, officeHost, StringComparison.OrdinalIgnoreCase) && (earlier?.Invoke(request) ?? true);
        });
    }
}
