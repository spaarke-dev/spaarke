using System.Text.Json;
using Microsoft.Extensions.Options;
using Spaarke.Scheduling;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30; ADR-036, ADR-052): the ODP poll's schedule, an <see cref="IScheduledJob"/> registered DISABLED with
/// <c>AddScheduledJob</c> in <c>RulesModule.Connectors.cs</c>. The host's lease gives one run at a time, scheduled or manual; this job takes no
/// lease itself (ADR-036 A1 rule 7).
/// </summary>
/// <remarks>
/// ADR-036 A1: rule 3, an event is idempotent on its candidate key and source reference, and the cursor is written after the intake takes it;
/// rule 4, a run does not throw for work the next tick revisits (no cursor moves past it) and returns <c>Success = false</c>; rule 5, one
/// heartbeat per attempt; rule 7, no dependency on the scheduler's store or lease.
/// </remarks>
internal sealed class OdpPollerJob : IScheduledJob
{
    /// <summary>The stable job id (the scheduler's run history keys off it).</summary>
    public const string JobIdConstant = "rules-uspto-odp-poller";

    /// <summary>Every four hours, UTC. The schedule ships disabled (U-12).</summary>
    internal const string DefaultCronSchedule = "15 */4 * * *";

    internal const string DeploymentOffCode = "odp.switch.deployment_off";

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<OdpPollerOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<OdpPollerJob> _logger;

    public OdpPollerJob(IServiceScopeFactory scopes, IOptions<OdpPollerOptions> options, TimeProvider time, ILogger<OdpPollerJob> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string JobId => JobIdConstant;

    /// <inheritdoc />
    public string DisplayName => "Docketing USPTO ODP Poller";

    /// <inheritdoc />
    public string Description =>
        "Reads the USPTO Open Data Portal transaction history of watched US patent and design applications and raises docket candidates for a " +
        "person to confirm (spaarke-rules-engine-r1 task 502; FR-30). Runs only when Rules:Connectors:Odp:Enabled and the tenant kill switches " +
        "both allow it.";

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _time.GetTimestamp();

        var report = OdpPollReport.Off(DeploymentOffCode);
        if (_options.Value.Enabled)
        {
            using var scope = _scopes.CreateScope();
            report = await scope.ServiceProvider.GetRequiredService<OdpPollerService>().RunAsync(cancellationToken).ConfigureAwait(false);
        }

        var summary = report.Summary;
        var code = report.ReasonCode ?? summary?.StopCode;
        var duration = _time.GetElapsedTime(started);

        _logger.Log(
            report.Success ? LogLevel.Information : LogLevel.Warning,
            "[RULES-ODP] heartbeat code={Code} watched={Watched} leftOut={LeftOut} requests={Requests} noRecord={NoRecord} events={Events} created={Created} " +
            "merged={Merged} unchanged={Unchanged} unmapped={Unmapped} malformed={Malformed} refused={Refused} failed={Failed} " +
            "notStored={NotStored} decidedForEarlierNumber={DecidedForEarlierNumber} attempt={Attempt} durationMs={DurationMs} runId={RunId} correlationId={CorrelationId}",
            code, summary?.Watched ?? 0, summary?.LeftOut ?? 0, summary?.Requests ?? 0, summary?.NoRecord ?? 0, summary?.Events ?? 0, summary?.Created ?? 0,
            summary?.Merged ?? 0, summary?.Unchanged ?? 0, summary?.Unmapped ?? 0, summary?.Malformed ?? 0, summary?.Refused ?? 0,
            summary?.Failed ?? 0, summary?.NotStored ?? 0, summary?.DecidedForEarlierNumber ?? 0,
            context.Attempt, (long)duration.TotalMilliseconds, context.RunId, context.CorrelationId);

        return new JobRunResult(
            Success: report.Success,
            ErrorMessage: report.Success
                ? null
                : $"{code ?? "odp.incomplete"}: not everything was read; the next run retries (failed {summary?.Failed ?? 0}, " +
                  $"skipped {summary?.Malformed ?? 0}, refused {summary?.Refused ?? 0}, not stored {summary?.NotStored ?? 0}, " +
                  $"decided for an earlier number {summary?.DecidedForEarlierNumber ?? 0}).",
            ProcessedItems: summary?.Created ?? 0,
            Duration: duration,
            ResultJson: JsonSerializer.Serialize(new { code, counts = summary, attempt = context.Attempt }, ResultJsonOptions));
    }
}
