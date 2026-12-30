using System.Text.Json;
using Spaarke.Scheduling;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30; ADR-036, ADR-052; shared with TSDR by task 503): an office poll's schedule, an
/// <see cref="IScheduledJob"/> registered DISABLED with <c>AddScheduledJob</c> in <c>RulesModule.Connectors.cs</c>. The host's lease gives one
/// run at a time, scheduled or manual; this job takes no lease itself (ADR-036 A1 rule 7).
/// </summary>
/// <remarks>
/// ADR-036 A1: rule 3, an event is idempotent on its candidate key and source reference, and the cursor is written after the intake takes it;
/// rule 4, a run does not throw for work the next tick revisits (no cursor moves past it) and returns <c>Success = false</c>; rule 5, one
/// heartbeat per attempt; rule 7, no dependency on the scheduler's store or lease.
/// </remarks>
internal abstract class ConnectorPollJob : IScheduledJob
{
    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopes;
    private readonly ConnectorFeed _feed;
    private readonly Func<ConnectorOptions> _options;
    private readonly ConnectorRequest _request;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    protected ConnectorPollJob(
        IServiceScopeFactory scopes, ConnectorFeed feed, Func<ConnectorOptions> options, ConnectorRequest request, TimeProvider time, ILogger logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _feed = feed ?? throw new ArgumentNullException(nameof(feed));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public abstract string JobId { get; }

    /// <inheritdoc />
    public abstract string DisplayName { get; }

    /// <inheritdoc />
    public abstract string Description { get; }

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _time.GetTimestamp();

        var options = _options();
        var report = ConnectorPollReport.Off(_feed.Code + ".switch.deployment_off");
        if (options.Enabled)
        {
            using var scope = _scopes.CreateScope();
            report = await scope.ServiceProvider.GetRequiredService<ConnectorPollService>()
                .RunAsync(_feed, options, _request, cancellationToken).ConfigureAwait(false);
        }

        var summary = report.Summary;
        var code = report.ReasonCode ?? summary?.StopCode;
        var duration = _time.GetElapsedTime(started);

        _logger.Log(
            report.Success ? LogLevel.Information : LogLevel.Warning,
            "[RULES-{Feed}] heartbeat code={Code} watched={Watched} requests={Requests} noRecord={NoRecord} events={Events} created={Created} " +
            "merged={Merged} unchanged={Unchanged} unmapped={Unmapped} malformed={Malformed} refused={Refused} failed={Failed} " +
            "notStored={NotStored} waiting={Waiting} decidedForEarlierNumber={DecidedForEarlierNumber} nobodyTold={NobodyTold} attempt={Attempt} durationMs={DurationMs} runId={RunId} correlationId={CorrelationId}",
            _feed.Name, code, summary?.Watched ?? 0, summary?.Requests ?? 0, summary?.NoRecord ?? 0, summary?.Events ?? 0, summary?.Created ?? 0,
            summary?.Merged ?? 0, summary?.Unchanged ?? 0, summary?.Unmapped ?? 0, summary?.Malformed ?? 0, summary?.Refused ?? 0,
            summary?.Failed ?? 0, summary?.NotStored ?? 0, summary?.Waiting ?? 0, summary?.DecidedForEarlierNumber ?? 0, summary?.NobodyTold ?? 0,
            context.Attempt, (long)duration.TotalMilliseconds, context.RunId, context.CorrelationId);

        return new JobRunResult(
            Success: report.Success,
            ErrorMessage: report.Success
                ? null
                : $"{code ?? _feed.Code + ".incomplete"}: not everything was read; the next run retries (failed {summary?.Failed ?? 0}, " +
                  $"skipped {summary?.Malformed ?? 0}, refused {summary?.Refused ?? 0}, not stored {summary?.NotStored ?? 0}, " +
                  $"decided for an earlier number {summary?.DecidedForEarlierNumber ?? 0}, of these nobody told {summary?.NobodyTold ?? 0}).",
            ProcessedItems: summary?.Created ?? 0,
            Duration: duration,
            ResultJson: JsonSerializer.Serialize(new { code, counts = summary, attempt = context.Attempt }, ResultJsonOptions));
    }
}
